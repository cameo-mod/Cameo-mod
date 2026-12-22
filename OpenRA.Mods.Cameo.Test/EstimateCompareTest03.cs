#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>E1-c2b: the DEV row `estimate_compare` (design section 6) and the counters of the calls outside the pass (addenda 03 and 05).</summary>
	[TestFixture]
	public sealed class EstimateCompareTest03
	{
		const string Host = "mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs";
		const string Seam = "mods/Cameo/Traits/BotModules/BotFogMemory.EstimateSeam.cs";
		const string Dev = "mods/Cameo/Traits/BotModules/BotFogMemory.EstimateDev.cs";
		const string Master = "mods/Cameo/Traits/BotModules/BotSituation.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static bool InDevBlock(string text, int at) =>
			text.LastIndexOf("#if CAMEO_DEV_LOGGING", at, StringComparison.Ordinal) > Math.Max(text.LastIndexOf("#endif", at, StringComparison.Ordinal), text.LastIndexOf("#else", at, StringComparison.Ordinal));

		[Test]
		public void ParityScalesTheRatioByRememberedOverEstimate()
		{
			Assert.That(EstimateCompareMath.ParityNew(120, 3000, 6000), Is.EqualTo(60), "the estimate holds twice the remembered value: half the ratio");
			Assert.That(EstimateCompareMath.ParityNew(120, 3000, 3000), Is.EqualTo(120), "nothing hidden: the same ratio");
			Assert.That(EstimateCompareMath.ParityNew(100, 1000, 3000), Is.EqualTo(33), "integer division, rounded down");
			Assert.That(EstimateCompareMath.ParityNew(120, 0, 6000), Is.EqualTo(-1), "no remembered value: the old ratio is the empty-enemy maximum and cannot be scaled");
			Assert.That(EstimateCompareMath.ParityNew(120, 3000, 0), Is.EqualTo(-1), "no estimate");
			Assert.That(EstimateCompareMath.ParityNew(-1, 3000, 6000), Is.EqualTo(-1));
			Assert.That(EstimateCompareMath.ParityNew(int.MaxValue, long.MaxValue, 1), Is.EqualTo(int.MaxValue), "saturates, never wraps");
		}

		[Test]
		public void ParityFlipsOnlyWhenTheGateWouldDecideDifferently()
		{
			Assert.That(EstimateCompareMath.ParityFlip(120, 60, 80), Is.True, "admitted today, refused with the estimate");
			Assert.That(EstimateCompareMath.ParityFlip(120, 80, 80), Is.False, "at the floor still admits");
			Assert.That(EstimateCompareMath.ParityFlip(60, 40, 80), Is.False, "refused both ways");
			Assert.That(EstimateCompareMath.ParityFlip(120, 60, 0), Is.False, "floor 0 = the gate is off");
			Assert.That(EstimateCompareMath.ParityFlip(120, -1, 80), Is.False, "not computable never flips");
		}

		[Test]
		public void PlaceAndRateValues()
		{
			Assert.That(EstimateCompareMath.Mid(new CPos(10, 20), new CPos(50, 40)), Is.EqualTo(new CPos(30, 30)));
			Assert.That(EstimateCompareMath.PlaceNew(400, 900), Is.EqualTo(900));
			Assert.That(EstimateCompareMath.PlaceNew(400, 100), Is.EqualTo(400), "never below today's value");
			Assert.That(EstimateCompareMath.PlaceNew(-5, -7), Is.EqualTo(0));

			// 25 ticks per second = 1500 ticks per game minute; 2000 milli per tick = 2 per tick = 3000 per game minute.
			Assert.That(EstimateCompareMath.RatePerGameMin(2000, 1500), Is.EqualTo(3000));
			Assert.That(EstimateCompareMath.RatePerGameMin(0, 1500), Is.EqualTo(0));
			Assert.That(EstimateCompareMath.RatePerGameMin(long.MaxValue, 1500), Is.EqualTo(long.MaxValue / 1000), "saturates");
		}

		[Test]
		public void ARowIsDueFirstEvery750TicksAndOnAVerdictChange()
		{
			Assert.That(EstimateCompareMath.Due(false, 0, 150, false, false), Is.True, "the first row");
			Assert.That(EstimateCompareMath.Due(true, 150, 899, false, false), Is.False);
			Assert.That(EstimateCompareMath.Due(true, 150, 900, false, false), Is.True, "750 ticks after the last row");
			Assert.That(EstimateCompareMath.Due(true, 150, 300, false, true), Is.True, "the verdict flipped");
			Assert.That(EstimateCompareMath.Due(true, 150, 300, true, false), Is.True, "and flipped back");
			Assert.That(EstimateCompareMath.Due(true, 150, 300, true, true), Is.False, "a standing flip is not a new row");
			Assert.That(EstimateCompareMath.Regular(true, 150, 300), Is.False, "a flip row carries no counters");
			Assert.That(EstimateCompareMath.Regular(true, 150, 900), Is.True);
		}

		[Test]
		public void TheFrameGivesTheBasePointOnlyForALivingEnemyWithARememberedBase()
		{
			var frame = new EnemyEstimateFrame(4, 2);
			frame.Begin(150, new CPos(0, 0), 1000);
			frame.SetEnemy(1, 5000, 1000, 0, 0, 100, true, new CPos(80, 60));
			frame.SetEnemy(2, 5000, 1000, 0, 0, 100, false, new CPos(7, 7));

			Assert.That(frame.TryBasePoint(1, out var cell), Is.True);
			Assert.That(cell, Is.EqualTo(new CPos(80, 60)));
			Assert.That(frame.TryBasePoint(2, out _), Is.False, "no base building remembered");
			Assert.That(frame.TryBasePoint(3, out _), Is.False, "not an enemy of this pass");
			Assert.That(frame.TryBasePoint(-1, out _), Is.False);
		}

		[Test]
		public void TheCompareRowIsDevOnlyAndReadsNoDecision()
		{
			var dev = Source(Dev);
			var master = Source(Master);

			// The situation calls it once, after the publish, inside a DEV block; the floor prior helper is DEV only too.
			var call = master.IndexOf("fogMemory?.EstimateCompare(tick, target, teamParity.RatioPct, enemyArmy, EstimateCompareFloorPrior(), this, estimateCompareProviders,", StringComparison.Ordinal);
			Assert.That(call, Is.GreaterThan(master.IndexOf("\t\t\tSituation = situation;\n", StringComparison.Ordinal)));
			Assert.That(InDevBlock(master, call), Is.True);
			Assert.That(InDevBlock(master, master.IndexOf("int EstimateCompareFloorPrior()", StringComparison.Ordinal)), Is.True);
			Assert.That(Regex.Matches(master, "EstimateCompare\\(").Count, Is.EqualTo(1), "one call site");

			// Values only: every block is there, no reader switch is live, and the host reads the frame directly (not a counted seam read).
			foreach (var field in new[]
			{
				"\"parity.old\"", "\"parity.new\"", "\"parity.floor\"", "\"parity.flip\"", ".Int(\"parity.live\", 0)", "\"place_home.own\"", "\"place_home.old\"", "\"place_home.new\"", "\"place_mid.own\"", "\"place_target.own\"",
				"\"place_mid.old\"", "\"place_mid.new\"", "\"place_target.old\"", "\"place_target.new\"", "\"prod_rate.old\"", "\"prod_rate.new\"",
			})
				Assert.That(dev, Does.Contain(field), field);

			Assert.That(dev, Does.Contain("var frame = estimateFront;"));
			Assert.That(dev, Does.Contain("var homeOld = merged.MergedThreatAt(home);"), "old = what the place readers use: every provider merged (Workhorse R1)");
			Assert.That(dev, Does.Contain("PlaceNew(homeOld, frame.UnlocatedAt(home))"));
			Assert.That(dev, Does.Contain("if (regular)\n\t\t\t\tline = EstimateCounters(line);"), "the whole-game counters ride on every regular row");
			foreach (var counter in new[]
			{
				"pass_us_max", "pass_over_500", "pass_over_1000", "hook_us_max", "hook_alloc_bytes_max", "kill_note_us_max", "kill_note_alloc_bytes_max", "unlocated_at_us_max",
				"unlocated_at_reads_max_per_tick", "seam_reads", "unlocated_at_reads", "pass_alloc_bytes_max", "pass_alloc_passes", "over_5ms", "nested_calls",
			})
				Assert.That(dev, Does.Contain("(\"" + counter + "\", "), counter);
		}

		[Test]
		public void TheFinalRowGoesThroughTheSinkFinishStepInDevBuildsOnly()
		{
			var dev = Source(Dev);
			var master = Source(Master);
			var installer = Source("mods/Cameo/Traits/BotDecisionLogInstaller.cs");
			var devInstaller = Source("mods/Cameo.Dev/CameoDevLogSinkInstaller.cs");
			var helper = Source("mods/CA/Traits/BotModules/IBotDecisionFinalRows.cs");

			// The estimate's row: the same counters as a regular compare row, written while the sink still takes rows.
			Assert.That(dev, Does.Contain("if (!EstimateOn || sink == null || !sink.Enabled)\n\t\t\t\treturn;\n\n\t\t\tsink.Commit(EstimateCounters(BotDecisionLine.Begin(\"decision\", tick, \"fog_memory\")"));
			Assert.That(dev, Does.Contain(".Str(\"topic\", \"estimate_final\")"));

			// The master module implements the interface in every build and writes only in DEV builds.
			Assert.That(master, Does.Contain("void IBotDecisionFinalRows.WriteFinalRows(IBotDecisionSink sink, int tick)\n\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\tfogMemory?.WriteEstimateFinalRow(sink, tick);\n#endif\n\t\t}"));

			// The release-log installer: inside the sink's finalRecords callback (so before the end record and the close), after the seats, DEV only.
			Assert.That(installer, Does.Contain("sink.WriteSeats(world, tick, \"seat_final\");\n#if CAMEO_DEV_LOGGING\n\t\t\tBotDecisionFinalRows.Write(world, sink, tick);\n#endif"));
			Assert.That(Regex.Matches(installer, "FinalRecords\\(").Count, Is.EqualTo(3), "game over, disposed, and the method");

			// The DEV sink: right before its Finish, which writes the end record.
			Assert.That(devInstaller, Does.Contain("if (decisions != null)\n\t\t\t\tBotDecisionFinalRows.Write(world, decisions, world.WorldTick);\n\n\t\t\thub?.EndJoin();\n\t\t\tScorecard?.Finish(world.WorldTick);\n\t\t\tdecisions?.Finish(world.WorldTick);"));

			// The order is fixed: player actors by actor id, and a closed or missing sink takes nothing.
			Assert.That(helper, Does.Contain(".OrderBy(a => a.ActorID)"));
			Assert.That(helper, Does.Contain("if (world == null || sink == null || !sink.Enabled)\n\t\t\t\treturn 0;"));
			Assert.That(BotDecisionFinalRows.Write(null, null, 0), Is.EqualTo(0));

			// One sink per game, so one final row per file (Workhorse C1 on 7097339d): the release-log sink stays off whenever the DEV sink's argument is set.
			Assert.That(OpenRA.Mods.Cameo.Traits.BotDecisionLogInstaller.ShouldStart(true, true, WorldType.Regular, false, false, true), Is.False);
			Assert.That(installer, Does.Contain("if (!ShouldStart(settingOn, CameoDevArgs.IsEnabled(DevSwitchArg), world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))\n\t\t\t\t\treturn;"));
		}

		[Test]
		public void TheCallsOutsideThePassAreTimedOnlyInDevBuilds()
		{
			var host = Source(Host);
			var seam = Source(Seam);
			var master = Source(Master);

			// The world events: the timed wrappers in DEV, the plain handlers otherwise.
			Assert.That(host, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tviewer.World.ActorRemoved += OnActorRemovedTimed;\n\t\t\t\tviewer.World.ActorAdded += OnActorAddedTimed;\n#else\n"
				+ "\t\t\t\tviewer.World.ActorRemoved += OnActorRemoved;\n\t\t\t\tviewer.World.ActorAdded += OnActorAdded;\n#endif\n"));

			// The kill note: the same body either way.
			Assert.That(host, Does.Contain("internal void NoteKill(Actor victim)\n\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\tEstimateKillNoteStart();\n\t\t\tNoteKillBody(victim);\n\t\t\tEstimateKillNoteStop();\n"
				+ "#else\n\t\t\tNoteKillBody(victim);\n#endif\n\t\t}"));

			// The place query: one seam method, timed in DEV; the trait getter goes through it and still clamps the cell.
			Assert.That(seam, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\treturn EstimateUnlocatedAtTimed(frame, cell);\n#else\n\t\t\treturn frame.UnlocatedAt(cell);\n#endif"));
			Assert.That(seam, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tEstimateSeamReads++;\n#endif"));
			Assert.That(master, Does.Contain("long IBotEnemyStrengthEstimate.UnlocatedAt(CPos cell) => fogMemory.EstimateUnlocatedAt(player.World.Map.Clamp(cell));"));
		}
	}
}
