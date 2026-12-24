#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// L3 read proof (LEARN_READINESS_02_PLAN 087e1b30; LEARN_COUNCIL step-3 shape). Pure checks of the unchanged Resolve values plus source pins.
	[TestFixture]
	public sealed class LearnReadProofL3Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		sealed class Knobs : IBotLearnedKnobs, IBotLearnReadNotes
		{
			public int? Permille;
			public int Notes;
			public int LastValue;
			public bool LastClampHit;

			public bool TryResolvePermille(string knob, out int permille)
			{
				permille = Permille ?? 1000;
				return Permille.HasValue;
			}

			public void NoteResolved(string knob, int prior, int min, int max, int value, bool clampHit)
			{
				Notes++;
				LastValue = value;
				LastClampHit = clampHit;
			}
		}

		[Test]
		public void ResolveValuesAreUnchanged()
		{
			Assert.That(RefineryLearn.Resolve(null, "k", 500, 0, 400), Is.EqualTo(400), "no provider = clamped prior");
			Assert.That(RefineryLearn.Resolve(new Knobs(), "k", 100, 0, 1000), Is.EqualTo(100), "knob not held = prior");
			Assert.That(RefineryLearn.Resolve(new Knobs { Permille = 1500 }, "k", 100, 0, 1000), Is.EqualTo(150));
			Assert.That(RefineryLearn.Resolve(new Knobs { Permille = 3000 }, "k", 100, 0, 200), Is.EqualTo(200), "learned value clamped");
			Assert.That(RefineryLearn.Resolve(new Knobs { Permille = -5 }, "k", 100, 0, 200), Is.EqualTo(0), "a negative factor reads as zero");
		}

		[Test]
		public void TheNoteIsDevOnlyAndCarriesTheClampHit()
		{
			var held = new Knobs { Permille = 3000 };
			RefineryLearn.Resolve(held, "k", 100, 0, 200);
#if CAMEO_DEV_LOGGING
			Assert.That(held.Notes, Is.EqualTo(1));
			Assert.That(held.LastValue, Is.EqualTo(200));
			Assert.That(held.LastClampHit, Is.True, "300 was clamped to 200");
			RefineryLearn.Resolve(held, "k", 50, 0, 200);
			Assert.That(held.LastClampHit, Is.False, "150 fits");
			var absent = new Knobs();
			RefineryLearn.Resolve(absent, "k", 500, 0, 400);
			Assert.That(absent.LastClampHit, Is.False, "a clamped prior is not a learned clamp hit");
#else
			Assert.That(held.Notes, Is.EqualTo(0), "a release build never calls the note");
#endif
		}

		[Test]
		public void TheSeamHooksAreCompiledOutOfARelease()
		{
			var seam = Source("mods/CA/Traits/BotModules/BotModuleLogic/RefineryLearn.cs");
			Assert.That(seam, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tstatic void NoteRead("));

			var module = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs");
			Assert.That(module, Does.Contain("var held = TryResolve(table, personality, knob, ownFaction, enemies, mainTarget, mainStyle, out permille);\n#if CAMEO_DEV_LOGGING\n\t\t\tif (Info.LearnCouncilActive)\n\t\t\t\tReadCouncil(personality, knob, mainTarget, mainStyle, held, ref permille);\n#endif\n\t\t\tenabled = true;\n\t\t\treturn held;"));
			Assert.That(module, Does.Contain("if (enabled)\n\t\t\t\tNoteKnobRead(knob, held, permille);"));
			Assert.That(module, Does.Contain("if (enabled && used == learned)\n\t\t\t{\n\t\t\t\tNoteKnobRead(knob, held, permille);\n\t\t\t\tRecordResolved(knob, prior, min, max, learned, learned != scaled, 0);"));
			Assert.That(module, Does.Contain("partial void NoteKnobRead(string knob, bool inTable, int permille);"), "no body in the release file");
			Assert.That(module, Does.Contain("ownFaction = OwnFactionOf(player);\n\t\t\tenemies = EnemyFactionsOf(world, player);"), "one owner of the faction context");

			var dev = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.ReadProofDev.cs");
			Assert.That(dev, Does.Contain("#if CAMEO_DEV_LOGGING\nusing System;"), "the whole note table is DEV only");
			Assert.That(dev.TrimEnd(), Does.EndWith("#endif"));
			Assert.That(dev, Does.Contain("if (readNotes.Count >= ReadNoteKeyCap)\n\t\t\t\t{\n\t\t\t\t\treadNoteOverflow++;"), "bounded per seat");
			var scopes = dev.Substring(dev.IndexOf("internal bool TryReadScopes", StringComparison.Ordinal));
			scopes = scopes.Substring(0, scopes.IndexOf("internal List<string> SnapshotKnobs", StringComparison.Ordinal));
			Assert.That(scopes, Does.Not.Contain("Refresh(").And.Not.Contain("refreshedAt").And.Not.Contain("ownFaction =").And.Not.Contain("enemies ="), "the proof touches no decision-path state");
		}

		[Test]
		public void TheWriterIsDevOnlyAndRegistered()
		{
			var writer = Source("mods/Cameo.Dev/LearnReadProofWriterDev.cs");
			Assert.That(writer, Does.Contain("public sealed class LearnReadProofWriterDev : IWorldLoaded, IGameOver, INotifyActorDisposing"), "no tick path");
			Assert.That(writer, Does.Contain("if (!AiMatchLogWriter.Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))"));
			foreach (var field in new[] { "\"read\"", "\"value\"", "\"value_changed\"", "\"clamp_hit\"", "\"prior\"", "\"value_differs_from_prior\"",
				"\"scope_global\"", "\"scope_own\"", "\"scope_enemy_eff\"", "\"scope_style\"", "\"snapshot_status\"", "\"snapshot_hash\"" })
				Assert.That(writer, Does.Contain(field), field);

			Assert.That(writer, Does.Contain("var seat = LearnAllExposure.SeatId(Array.IndexOf(world.Players, p));"), "the exposure record's seat key (0-based)");
			Assert.That(writer, Does.Contain("AiMatchLogWriter.AppendString(b, \"game_id\", uid);"), "the exposure record's game key");
			Assert.That(writer, Does.Not.Contain("SeatKey(").And.Not.Contain("\"game_uid\""), "no second key scheme");
			Assert.That(Source("packaging/dev-logging.yaml"), Does.Contain("\tLearnReadProofWriterDev:"));
			Assert.That(Source("packaging/world.yaml"), Does.Not.Contain("LearnReadProofWriterDev"));
		}
	}
}
