#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN-ALL-02 P1c-2: the DEV exposure record (pure half).
	[TestFixture]
	public sealed class LearnAllExposureTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The same line is a fixture of tools/tests/test_learn_all_fitter.py (ExposureWriterFormat): the writer and the fitter agree on it byte for byte.
		public const string GoldenLine = "{\"game_id\":\"g1\",\"seq\":1700000000,\"seat\":\"seat_2\",\"personality\":\"rush\",\"own_faction\":\"gdi\",\"main_target\":\"nod\",\"main_target_style\":\"boom\","
			+ "\"enemies\":[{\"faction\":\"nod\",\"weight\":2},{\"faction\":null,\"weight\":1}],\"knobs\":[{\"knob\":\"wave_role.frontline\",\"signal\":0.4},{\"knob\":\"refinery.spacing\",\"signal\":null}]}";

		static readonly LearnSeatContext Ctx = new("gdi", ["nod", "", "nod"], "nod", "boom", "rush");

		[Test]
		public void TheRecordIsExactlyTheFitterFormatWithPerPlayerWeightsAndRandomAsNull()
		{
			var signals = LearnAllExposure.Sanitize([new LearnSignal("wave_role.frontline", 0.4), new LearnSignal("refinery.spacing", null)], out var dropped);
			Assert.That(dropped, Is.EqualTo(0));
			Assert.That(LearnAllExposure.Record("g1", 1700000000, LearnAllExposure.SeatId(2), Ctx, signals), Is.EqualTo(GoldenLine));
		}

		[Test]
		public void SignalsAreSanitizedAndAnUnarmedOrUnsafeSeatIsNotWritten()
		{
			var s = LearnAllExposure.Sanitize([new LearnSignal("a.b", 5.0), new LearnSignal("a.b", -1.0), new LearnSignal("Bad Knob", 0.1), new LearnSignal("x__y", 0.1), new LearnSignal("n", double.NaN)], out var dropped);
			Assert.That(dropped, Is.EqualTo(3), "a duplicate keeps the first; an uppercase or '__' knob id is dropped");
			Assert.That(s[0].Value, Is.EqualTo(1.0), "clamped to [-1, 1]");
			Assert.That(s[1].Value, Is.Null, "NaN is no evidence");
			Assert.That(LearnAllExposure.Record("g1", 1, "seat_0", Ctx, []), Is.Null, "no armed knob = no record");
			Assert.That(LearnAllExposure.Record("g1", 1, "seat_0", new LearnSeatContext("gdi", [], "", null, "a__b"), s), Is.Null, "a personality with '__' would make the fitter refuse the whole game");
			Assert.That(LearnAllExposure.Record("g 1", 1, "seat_0", Ctx, s), Is.Null, "a game id the fitter refuses");
		}

		[Test]
		public void TheContractHashMovesWithAnyFieldChangeOrVersion()
		{
			var fields = new List<string>(ContextFeatureVector.SchemaFields(ContextFeatureKind.Map));
			var baseline = LearnAllExposure.ContractHash(ContextFeatureVector.Version, fields);
			Assert.That(LearnAllExposure.FeatureContractHash, Is.EqualTo(baseline));

			var added = new List<string>(fields) { "extra_field" };
			var removed = new List<string>(fields);
			removed.RemoveAt(0);
			var reordered = new List<string>(fields);
			(reordered[0], reordered[1]) = (reordered[1], reordered[0]);
			Assert.That(LearnAllExposure.ContractHash(ContextFeatureVector.Version, added), Is.Not.EqualTo(baseline), "an added field");
			Assert.That(LearnAllExposure.ContractHash(ContextFeatureVector.Version, removed), Is.Not.EqualTo(baseline), "a removed field");
			Assert.That(LearnAllExposure.ContractHash(ContextFeatureVector.Version, reordered), Is.Not.EqualTo(baseline), "a reordered field");
			Assert.That(LearnAllExposure.ContractHash(ContextFeatureVector.Version + 1, fields), Is.Not.EqualTo(baseline), "a new version");
		}

		[Test]
		public void TheMapRecordCarriesEveryFieldInContractOrderWithNoMapIdentity()
		{
			var signals = LearnAllExposure.Sanitize([new LearnSignal("wave_role.frontline", 0.4)], out _);
			var line = LearnAllExposure.Record("g1", 1, "seat_0", Ctx, signals, new ContextFeatureVector(ContextFeatureKind.Map));
			var names = ContextFeatureVector.SchemaFields(ContextFeatureKind.Map);
			Assert.That(line, Does.Contain("\"map_features\":[{\"value\":-1,\"present\":false}"), "a field the vector does not hold is written as missing");
			Assert.That(line.Split("{\"value\":").Length - 1, Is.EqualTo(names.Count), "one entry per contract field");
			Assert.That(line, Does.EndWith("\"feature_contract\":{\"version\":1,\"sha256\":\"" + LearnAllExposure.FeatureContractHash + "\"}}"));
			foreach (var name in names)
				Assert.That(name, Does.Not.Contain("uid").And.Not.Contain("name").And.Not.Contain("title").And.Not.EqualTo("id"), "a map field carries no map identity");
		}

		[Test]
		public void EventsAreWrittenOnlyForCountedKnobsAndNeverNegativeAndNoMapKeepsTheOldShape()
		{
			var s = LearnAllExposure.Sanitize([new LearnSignal("a.b", 0.5, (2, 1)), new LearnSignal("c.d", null), new LearnSignal("e.f", 0.0, (-3, 4))], out var dropped);
			Assert.That(dropped, Is.EqualTo(0));
			Assert.That(s[2].Events.Value.Up, Is.EqualTo(0), "a negative count is clamped to zero");
			var line = LearnAllExposure.Record("g1", 1, "seat_0", Ctx, s);
			Assert.That(line, Does.Contain("{\"knob\":\"a.b\",\"signal\":0.5,\"events\":{\"up\":2,\"down\":1}}"));
			Assert.That(line, Does.Contain("{\"knob\":\"c.d\",\"signal\":null}"), "an uncounted knob has no events key");
			Assert.That(line, Does.Contain("{\"knob\":\"e.f\",\"signal\":0,\"events\":{\"up\":0,\"down\":4}}"));
			Assert.That(line, Does.Not.Contain("map_features"), "no map vector = the pre-MAPFEAT record shape");
		}

		[Test]
		public void ReleaseNeverCallsTheSignalSeamAndTheWriterIsDevOnlyAndRegistered()
		{
			foreach (var file in new[] { "mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs", "mods/CA/Traits/BotModules/IBotLearnSignals.cs" })
				Assert.That(Source(file), Does.Not.Contain(".CollectLearnSignals("), file + ": release code never calls the signal seam");

			var writer = Source("mods/Cameo.Dev/LearnAllExposureWriterDev.cs");
			Assert.That(writer, Does.Contain("IGameOver.GameOver").And.Contain("provider.CollectLearnSignals(end, raw)"), "called once per seat from the game-over hook");
			Assert.That(writer, Does.Contain("p.IsBot && !p.NonCombatant && !p.Spectating"), "bot seats only");
			Assert.That(Source("packaging/dev-logging.yaml"), Does.Contain("LearnAllExposureWriterDev:"), "registered in the DEV rules only");
			Assert.That(Source("packaging/ai.yaml"), Does.Not.Contain("LearnAllExposureWriterDev"), "the release rules never mention the DEV writer");

			var module = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs");
			Assert.That(module, Does.Contain("public LearnSeatContext SeatContext()"));
			Assert.That(module.Split("lastMainTarget").Length - 1, Is.EqualTo(3), "lastMainTarget: field, set once in ObserveMainTarget, read once in SeatContext; no decision path reads it");

			// The writer's tick must not move the decision path's refresh phase or cache (CM review of c3e1e89b): it only calls the non-caching observer; SeatContext (which refreshes) is game-over only.
			var tick = writer.Substring(writer.IndexOf("void ITick.Tick", StringComparison.Ordinal), writer.IndexOf("void IGameOver.GameOver", StringComparison.Ordinal) - writer.IndexOf("void ITick.Tick", StringComparison.Ordinal));
			Assert.That(tick, Does.Contain("ObserveMainTarget()").And.Not.Contain("SeatContext(").And.Not.Contain("Refresh"), "the tick path never refreshes the module");
			var observeStart = module.IndexOf("public void ObserveMainTarget()", StringComparison.Ordinal);
			var readStart = module.IndexOf("(string Faction, string Style) ReadMainTarget()", observeStart, StringComparison.Ordinal);
			var observe = module.Substring(observeStart, readStart - observeStart);
			Assert.That(observe, Does.Contain("ReadMainTarget()").And.Not.Contain("Refresh(").And.Not.Contain("refreshedAt").And.Not.Contain("ownFaction =").And.Not.Contain("enemies ="), "the observer reads the live providers and touches no decision-path state");
			var read = module.Substring(readStart, module.IndexOf("internal static (string Faction, string Style) MainTargetContext", readStart, StringComparison.Ordinal) - readStart);
			Assert.That(read, Does.Not.Contain("Refresh(").And.Not.Contain("refreshedAt").And.Not.Contain("ownFaction =").And.Not.Contain("enemies ="), "the shared live read caches nothing (only the provider arrays are resolved once)");
			Assert.That(writer.Split("SeatContext(").Length - 1, Is.EqualTo(1), "SeatContext is read once, in the game-over hook");
		}
	}
}
