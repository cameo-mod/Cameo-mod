#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BDL-ALL-02 (USER: "all states from ALL bot modules"): a state line per enabled bot module, the economy/army series and every unit pick
	// (the team-lead hold reason is W1-LOG-01's). Source pins read the copies under source/.
	[TestFixture]
	public sealed class BotDecisionLogAll01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void AnEveryCallNoteWritesEachTimeAndStillCounts()
		{
			var t = new BotDecisionReasonTracker("pick");
			Assert.That(t.Note(10, "m", 1, "queued", forceEmit: true), Is.Not.Null);
			Assert.That(t.Note(11, "m", 1, "queued", forceEmit: true), Is.Not.Null);
			Assert.That(t.Note(12, "m", 1, "queued"), Is.Null, "the change-only form is unchanged");
			Assert.That(t.Describe(BotDecisionLine.Begin("state", 300, "m")).Build(), Does.Contain("\"pick_counts\":\"queued=3\""));
		}

		[Test]
		public void EveryPickOfAUnitIsWrittenAndTheRefusalReasonIsJoinedOnlyWithTheLogOn()
		{
			var log = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs");
			Assert.That(log, Does.Contain("NotePick(queue, \"queued\", name, fullCost, refused, true);"));
			Assert.That(log, Does.Contain("NotePick(queue, \"refused_\", name, fullCost, refused, true, why);"));
			Assert.That(log, Does.Contain("NotePick(queue, \"none_affordable\", null, 0, refused, false);"));
			Assert.That(log, Does.Contain("NotePick(queue, \"no_buildable\", null, 0, refused, false);"));
			Assert.That(log, Does.Not.Contain("\"no_candidate\""));
			Assert.That(log, Does.Not.Contain("\"empty\""));
			Assert.That(log, Does.Not.Contain("\"refused_\" + why"));

			var body = log[log.IndexOf("void NotePick(", StringComparison.Ordinal)..];
			Assert.That(body.IndexOf("if (!DecisionLogOn || queue == null)", StringComparison.Ordinal),
				Is.LessThan(body.IndexOf("reason += why;", StringComparison.Ordinal)), "the string is built after the log check");
		}

		[Test]
		public void TheBotWritesModuleStatesAndSeriesOnlyWhileTheLogRuns()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");
			Assert.That(bot, Does.Contain("\t\t\tRegisterModuleLog(p);\n\t\t}\n"), "armed at the end of Activate");
			Assert.That(bot, Does.Contain("\t\t\tif (moduleLogOn)\n\t\t\t\tCountQueuedOrder(item.Issuer);\n"), "orders are counted only with the log on");
			Assert.That(bot, Does.Contain("\t\t\t\t\t\tif (moduleLogOn)\n\t\t\t\t\t\t{\n\t\t\t\t\t\t\tvar started = System.Diagnostics.Stopwatch.GetTimestamp();"),
				"a normal build times a module only with the log on");

			var log = Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");
			Assert.That(log, Does.Contain("if (decisionHub?.Decisions.Enabled != true)\n\t\t\t\treturn;\n\n\t\t\tmoduleLogOn = true;"), "release keeps the gate");
			Assert.That(log, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t// BOT-DECISION-LOG-01 (DEV)"), "DEV does not gate on the null sink at Activate");
			Assert.That(log, Does.Contain("\t\t\tArmModuleLogCounters(p);\n\t\t\tdecisionHub?.RegisterDecisionSource(this);\n#else"),
				"DEV queues the bot for the install replay");
			Assert.That(log, Does.Contain("void ArmModuleLogCounters(OpenRA.Player p)"), "the counters are armed in one place");
			Assert.That(log, Does.Contain("\t\t\tmoduleLogOn = true;\n#endif\n\t\t\tResolveModuleLogSeat();"), "DEV arms at the replay in DescribeSwitches");
			Assert.That(log, Does.Contain("BotDecisionLine.Begin(\"series\", tick, \"modular_bot\")"));
			foreach (var field in new[] { "\"cash\"", "\"army_value\"", "\"own_units\"", "\"units_lost\"", "\"buildings_lost\"", "\"deaths_cost\"",
				"\"enemy_seen_unit_value\"", "\"enemy_seen_building_value\"", "\"module_state\"", "\"orders\"", "\"us_total\"", "\"us_max\"" })
				Assert.That(log, Does.Contain(field), field);

			// Observation only: what the player can see now, no order, no random draw, no latch.
			Assert.That(log, Does.Contain("a.CanBeViewedByPlayer(player)"));
			foreach (var banned in new[] { "QueueOrder", "IssueOrder", "random", ".Off(" })
				Assert.That(log, Does.Not.Contain(banned), banned);
		}

		[Test]
		public void ModuleSeatIsResolvedAgainAtObservationAfterActivation()
		{
			var log = Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");
			Assert.That(log, Does.Contain("if (moduleLogSeat < 0)\n\t\t\t\tmoduleLogSeat = Array.IndexOf(world.Players, player);"));
			var switches = log.IndexOf("void IBotDecisionSource.DescribeSwitches", StringComparison.Ordinal);
			var state = log.IndexOf("void IBotDecisionSource.DescribeState", StringComparison.Ordinal);
			Assert.That(log[switches..state], Does.Contain("ResolveModuleLogSeat();"));
			Assert.That(log[state..], Does.Contain("ResolveModuleLogSeat();"));
		}

		[Test]
		public void TheSeriesScanRunsInBoundedSlicesEachTickAndTheDumpOnlyReadsIt()
		{
			var log = Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");
			var tick = Source("mods/Cameo/Traits/ModularBot.cs");
			Assert.That(tick, Does.Contain("if (moduleLogOn)\n\t\t\t\tStepSeriesScan();"));
			Assert.That(log, Does.Contain("const int SeriesScanActorsPerTick = 200;"));
			var series = log.IndexOf("BotDecisionLine SeriesLine(int tick)", StringComparison.Ordinal);
			Assert.That(series, Is.GreaterThan(0));
			Assert.That(log[series..], Does.Not.Contain("ActorsHavingTrait<Valued>"));
			Assert.That(log[series..], Does.Contain("series_scan_from_tick"));
		}

		[Test]
		public void TheModuleHookIsOptionalAndAFailingHookDoesNotStopTheRest()
		{
			var log = Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");
			Assert.That(log, Does.Contain("if (t is IBotModuleStateLog hook)"));
			Assert.That(log, Does.Contain("line.Str(\"hook_error\", e.GetType().Name);"));
		}

		[Test]
		public void EverySeriesLineCarriesItsOwnCostAsItsLastField()
		{
			// The series scan is the one unbounded walk: its row records what it cost, so the first log-on game can be gated on us < 5000.
			var log = Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");
			// BDL-HARDEN-03: the scan is sliced per tick; the clock runs per slice (StepSeriesScan) and the row reports the sum (scan.Ticks).
			var step = log[log.IndexOf("void StepSeriesScan()", StringComparison.Ordinal)..];
			step = step[..step.IndexOf("/// <summary>", 1, StringComparison.Ordinal)];
			var started = step.IndexOf("var started = System.Diagnostics.Stopwatch.GetTimestamp();", StringComparison.Ordinal);
			var slice = step.IndexOf("ScanSeriesActor(scan, scan.Actors[scan.Pos]);", StringComparison.Ordinal);
			Assert.That(started, Is.LessThan(slice), "the clock starts before the slice");
			Assert.That(slice, Is.LessThan(step.IndexOf("scan.Ticks += System.Diagnostics.Stopwatch.GetTimestamp() - started;", StringComparison.Ordinal)), "the slice time is summed after the slice");
			Assert.That(log, Does.Contain("return line.Int(\"scanned_actors\", scan.Scanned).Int(\"series_scan_from_tick\", scan.StartTick).Long(\"us\", Micros(scan.Ticks));"));
		}

		[Test]
		public void AHoldDecidedBeforeTheLaunchInputsAreMeasuredDoesNotShowThePreviousOnes()
		{
			var squad = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(squad, Does.Contain("void CreateAttackForce(IBot bot, bool aggForce = false)\n\t\t{\n\t\t\tbdlLaunchInputsCurrent = false;"));
			Assert.That(squad, Does.Contain("\t\t\tbdlMaxIdle = maxIdleUnits;\n\t\t\tbdlLaunchInputsCurrent = true;\n\t\t\tbdlLaunchInputsTick = World.WorldTick;\n"));
			var log = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.DecisionLog.cs");
			Assert.That(log, Does.Contain("line.Bool(\"launch_inputs_current_evaluation\", bdlLaunchInputsCurrent);\n\t\t\tif (bdlLaunchInputsCurrent)\n\t\t\t\tline.Int(\"pool\", bdlPool)"));
			Assert.That(log, Does.Contain(".Int(\"launch_inputs_sample_tick\", bdlLaunchInputsTick)"));
		}

		[Test]
		public void EveryWrittenLineEndsWithItsRunningNumber()
		{
			var lines = new System.Collections.Generic.List<string>();
			var sink = new OpenRA.Mods.Cameo.Traits.BotDecisionLogSink(text => { lines.AddRange(text.Split('\n', StringSplitOptions.RemoveEmptyEntries)); return true; }, () => { });
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			sink.Commit(BotDecisionLine.Begin("decision", 2, "m").Int("seat", 1));
			sink.Tick(2, _ => { });
			// header, tick 1, decision, tick 2 (BDL-HARDEN-02: every tick writes its tick record)
			Assert.That(lines, Has.Count.EqualTo(4));
			for (var i = 0; i < lines.Count; i++)
				Assert.That(lines[i], Does.EndWith($",\"seq\":{i + 1}}}"));
			Assert.That(lines[2], Does.StartWith("{\"v\":1,\"kind\":\"decision\"").And.EndWith(",\"seq\":3}"));
		}

		[Test]
		public void OnlyBotSeatsRegisterAndCachedValuesCarryTheirSampleTick()
		{
			var hub = Source("mods/CA/Traits/BotModules/CameoLogHub.cs");
			Assert.That(hub, Does.Contain("if (owner != null && !owner.IsBot)\n\t\t\t\treturn;"));
			foreach (var file in new[] { "mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs", "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.DecisionLog.cs",
				"mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs", "mods/CA/Traits/BotModules/BotModuleLogic/CrawlDecisionLog.cs",
				"mods/Cameo/Traits/BotModules/ArmyFirstBotModule.cs", "mods/Cameo/Traits/BotModules/BaseRepairBotModule.cs",
				"mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs", "mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.DecisionLog.cs",
				"mods/Cameo/Traits/BotModules/UnitRepairBotModule.cs" })
				Assert.That(System.Text.RegularExpressions.Regex.IsMatch(Source(file), @"RegisterDecisionSource\(this, [^)]+\)"), file);

			var t = new BotDecisionReasonTracker("attack");
			Assert.That(t.Describe(BotDecisionLine.Begin("state", 300, "m")).Build(), Does.Contain("\"attack_last_tick\":-1"));
			t.Note(120, "m", 1, "launch");
			Assert.That(t.Describe(BotDecisionLine.Begin("state", 300, "m")).Build(), Does.Contain("\"attack_last_tick\":120"));

			var log = Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");
			foreach (var field in new[] { "\"window_from_tick\"", "\"income_since_last\"", "\"harvesters\"", "\"harvester_value\"", "\"value_lost_since_last\"" })
				Assert.That(log, Does.Contain(field), field);
		}

		[Test]
		public void TheProductionGateLogNamesTheVoterTheGateFoundAndAsksNoVoterAgain()
		{
			var log = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs");
			Assert.That(log, Does.Contain("line.Str(\"first_pause_voter\", firstVoter?.GetType().Name);"));
			Assert.That(log, Does.Not.Contain("PauseUnitProduction").And.Not.Contain("paused_by"));
			var ub = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(ub, Does.Contain("NoteProductionGate(\"held\", firstVoter: firstPauseVoter);"));
		}
	}
}
