#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Cameo.Traits.BotModules;
#endif

namespace OpenRA.Mods.Cameo.Test
{
	// FIFTH-SCOPE-SHADOW-01 (b): the map row of the read proof. Shadow only: it compares the seats' raw map vectors and changes nothing.
	[TestFixture]
	public sealed class M910MapScopeShadow01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheWriterWritesOneMapRowAtGameEndAndNowhereElse()
		{
			var writer = Source("mods/Cameo.Dev/LearnReadProofWriterDev.cs");
			Assert.That(writer, Does.Contain("\t\t\t\twriter.Flush(world.WorldTick, finalRecord: true);\n\t\t\t\tWriteMapRow(world);\n\t\t\t\twriter.EndTerminal(world.WorldTick);"),
				"the end rows are handed over first, so a refused map row cannot cost them");
			Assert.That(writer.IndexOf("WritePhase(world, \"end\");", StringComparison.Ordinal),
				Is.LessThan(writer.IndexOf("writer.Flush(world.WorldTick, finalRecord: true);", StringComparison.Ordinal)));
			Assert.That(writer.Split("WriteMapRow(world);").Length - 1, Is.EqualTo(1), "one call, in the end phase");
			Assert.That(writer.Split("MapRow(world)").Length - 1, Is.EqualTo(2), "the call and the guarded write");
			Assert.That(writer, Does.Contain("var b = Start(world, \"map\", \"end\", \"\");"));
			Assert.That(writer, Does.Contain("MapScopeShadowDev.AppendRow(b, vectors, LearnAllExposure.FeatureContractVersion, LearnAllExposure.FeatureContractHash);"),
				"the exposure record's contract, so a position means the same field in both files");
			Assert.That(writer, Does.Contain("botSeats.Add(new BotSeat { Seat = seat, Module = p.PlayerActor.TraitsImplementing<LearnAllBotModule>().FirstOrDefault() });\n\t\t\t\tbotPlayerActors.Add(p.PlayerActor);"),
				"the same seats, fixed at load");
			Assert.That(writer, Does.Contain("public sealed class LearnReadProofWriterDev : IWorldLoaded, IGameOver, INotifyActorDisposing"), "still no tick path");
		}

#if CAMEO_DEV_LOGGING
		static readonly IReadOnlyList<string> Names = ContextFeatureVector.SchemaFields(ContextFeatureKind.Map);

		static ContextFeatureVector Vector(params (string Name, int Value)[] values) =>
			new(ContextFeatureKind.Map, values.Select(v => new KeyValuePair<string, ContextFeatureMeasurement>(v.Name, ContextFeatureMeasurement.Observed(v.Value))));

		static int At(string name)
		{
			for (var i = 0; i < Names.Count; i++)
				if (Names[i] == name)
					return i;

			throw new ArgumentException(name);
		}

		const string Water = "water_share_permille";
		const string Open = "openness_permille";

		[Test]
		public void SeatsWithTheSameValuesAgree()
		{
			var fields = MapScopeShadowDev.Agree([Vector((Water, 120), (Open, 0)), Vector((Water, 120), (Open, 0))], out var vectors);
			Assert.That(vectors, Is.EqualTo(2));
			Assert.That(fields, Has.Length.EqualTo(Names.Count));
			Assert.That(fields[At(Water)], Is.EqualTo(new MapScopeShadowDev.Field(120, true, true)));
			Assert.That(fields[At(Open)], Is.EqualTo(new MapScopeShadowDev.Field(0, true, true)), "a measured zero is a value");
			Assert.That(fields.All(f => f.Agree), Is.True, "a field missing for every seat agrees");
			Assert.That(fields.Count(f => f.Present), Is.EqualTo(2));
		}

		[Test]
		public void OneDifferentValueOrPresenceIsNotAgreed()
		{
			var fields = MapScopeShadowDev.Agree([Vector((Water, 120), (Open, 0)), Vector((Water, 121))], out _);
			Assert.That(fields[At(Water)].Agree, Is.False, "120 against 121");
			Assert.That(fields[At(Open)].Agree, Is.False, "missing is not zero");
			Assert.That(fields[At(Open)], Is.EqualTo(new MapScopeShadowDev.Field(0, true, false)), "the first seat's value is shown, flagged as not agreed");
			Assert.That(fields.Count(f => !f.Agree), Is.EqualTo(2), "every other field is missing for both");
		}

		[Test]
		public void ASeatWithoutAVectorIsCountedByTheCallerAndNotGuessed()
		{
			var fields = MapScopeShadowDev.Agree([null, Vector((Water, 7)), new ContextFeatureVector(ContextFeatureKind.Opponent)], out var vectors);
			Assert.That(vectors, Is.EqualTo(1), "a null seat and a vector of another kind are no map vector");
			Assert.That(fields[At(Water)], Is.EqualTo(new MapScopeShadowDev.Field(7, true, true)));

			fields = MapScopeShadowDev.Agree([null, null], out vectors);
			Assert.That(vectors, Is.Zero);
			Assert.That(fields.Any(f => f.Agree || f.Present), Is.False, "no vector: nothing agrees, nothing is present");
			Assert.That(fields.All(f => f.Value == -1), Is.True);
		}

		static string Row(IReadOnlyList<ContextFeatureVector> seats, string sha = "0123456789abcdef")
		{
			var b = new StringBuilder("{\"kind\":\"map\"");
			MapScopeShadowDev.AppendRow(b, seats, 2, sha);
			return b.Append('}').ToString();
		}

		[Test]
		public void TheRowHoldsOnlyThePinnedKeysAndNumbers()
		{
			var row = Row([Vector((Water, 120)), Vector((Water, 120)), null]);
			var keys = Regex.Matches(row, "\"([a-z0-9_]+)\":").Select(m => m.Groups[1].Value).ToArray();
			Assert.That(keys, Is.EqualTo(new[]
			{
				"kind", "seats", "vectors", "contract_version", "contract_sha256", "phi_contract", "r", "fields", "fields_agreed", "values", "present", "agree"
			}));
			Assert.That(row, Does.Contain(",\"seats\":3,\"vectors\":2,\"contract_version\":2,\"contract_sha256\":\"0123456789abcdef\",\"phi_contract\":\"EMPTY\",\"r\":1000,"));
			Assert.That(row, Does.Contain($",\"fields\":{Names.Count},\"fields_agreed\":{Names.Count},"));

			// After the head the row is three arrays of integers, one entry per schema field: no field name and no other text.
			var arrays = Regex.Match(row, "\"values\":\\[([-0-9,]+)\\],\"present\":\\[([01,]+)\\],\"agree\":\\[([01,]+)\\]\\}$");
			Assert.That(arrays.Success, Is.True, row);
			var values = arrays.Groups[1].Value.Split(',');
			var present = arrays.Groups[2].Value.Split(',');
			Assert.That(values, Has.Length.EqualTo(Names.Count));
			Assert.That(present, Has.Length.EqualTo(Names.Count));
			Assert.That(arrays.Groups[3].Value.Split(','), Has.Length.EqualTo(Names.Count));
			Assert.That(values[At(Water)], Is.EqualTo("120"));
			Assert.That(present[At(Water)], Is.EqualTo("1"));
			Assert.That(values.Count(v => v == "-1"), Is.EqualTo(Names.Count - 1));
			foreach (var name in Names)
				Assert.That(row, Does.Not.Contain(name), name);
		}

		[Test]
		public void AContractHashThatIsNotLowerHexIsNotWritten()
		{
			Assert.That(Row([Vector((Water, 1))], "ab\"cd"), Does.Contain(",\"contract_sha256\":\"\","));
			Assert.That(Row([Vector((Water, 1))], null), Does.Contain(",\"contract_sha256\":\"\","));
		}

		[Test]
		public void TheShadowValueIsNeutral()
		{
			Assert.That(MapScopeShadowDev.NeutralR, Is.EqualTo(LearnCouncilR.One), "R = 1000 means the four-scope value, exactly");
		}
#endif
	}
}
