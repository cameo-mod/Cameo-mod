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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BDL-COMPLETE-01 commit 2: why bots attack or hold, produce or stall, hold READY buildings and fire support powers. Source pins read the
	// copies under source/.
	[TestFixture]
	public sealed class BotDecisionLogCoverage02Test
	{
		sealed class CountingSource : IBotDecisionSource
		{
			public readonly List<int> StateTicks = new();
			public string ModuleId => "s";
			public void DescribeSwitches(IBotDecisionSink sink, int tick) { }
			public void DescribeState(IBotDecisionSink sink, int tick) => StateTicks.Add(tick);
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[OneTimeSetUp]
		public void DebugChannel() => Log.AddChannel("debug", null);

		[Test]
		public void AReasonIsWrittenOnChangeAndOncePer300TicksWhileItHolds()
		{
			var t = new BotDecisionReasonTracker("attack");
			Assert.That(t.Note(10, "m", 1, "below_launch_bar"), Is.Not.Null);
			Assert.That(t.Note(11, "m", 1, "below_launch_bar"), Is.Null);
			Assert.That(t.Note(12, "m", 1, "combat_veto"), Is.Not.Null);
			Assert.That(t.Note(13, "m", 1, "combat_veto"), Is.Null);
			Assert.That(t.Note(12 + BotDecisionLogSchema.StatePeriodTicks - 1, "m", 1, "combat_veto"), Is.Null);
			var again = t.Note(12 + BotDecisionLogSchema.StatePeriodTicks, "m", 1, "combat_veto");
			Assert.That(again, Is.Not.Null);
			Assert.That(again.Build(), Does.Contain("\"topic\":\"attack\"").And.Contain("\"reason\":\"combat_veto\"").And.Contain("\"seat\":1"));

			var state = t.Describe(BotDecisionLine.Begin("state", 400, "m")).Build();
			Assert.That(state, Does.Contain("\"attack_last\":\"combat_veto\""));
			Assert.That(state, Does.Contain("\"attack_counts\":\"below_launch_bar=2;combat_veto=4\""));
			Assert.That(t.Describe(BotDecisionLine.Begin("state", 700, "m")).Build(), Does.Contain("\"attack_counts\":\"\""), "counts reset per dump");
		}

		[Test]
		public void StateDumpsAreSpreadOverTheWholePeriod()
		{
			var sink = new BotDecisionLogSink(_ => true, () => { });
			var sources = Enumerable.Range(0, 70).Select(_ => new CountingSource()).ToArray();
			foreach (var s in sources)
				sink.Register(s);

			for (var tick = 1; tick <= 2 * BotDecisionLogSchema.StatePeriodTicks + sources.Length; tick++)
				sink.Tick(tick, _ => { });

			for (var i = 0; i < sources.Length; i++)
				Assert.That(sources[i].StateTicks, Is.EqualTo(new[] { 300 + i, 600 + i }), "source " + i + " (BDL-ALL-02: spread over the whole 300-tick period)");
		}

		[Test]
		public void TheSquadManagerNamesEveryAttackHoldAndTheLaunch()
		{
			var q = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			foreach (var reason in new[] { "team_lead_hold", "blob_leader_hold", "wave_below_minimum", "wave_mix_hold", "stage_composition_hold",
				"defend_mission_hold", "combat_veto", "below_launch_bar" })
				Assert.That(q, Does.Contain("NoteAttack(\"" + reason + "\");"), reason);

			Assert.That(q, Does.Contain("NoteAttack(aggForce ? \"launch_agg_team\" : teamFollowerLaunch ? \"launch_team_order\" : \"launch\");"));
			Assert.That(q, Does.Contain("\t\t\tRegisterDecisionLog();\n\t\t\tnotifyPositionsUpdated ="));
			Assert.That(q, Does.Contain("\t\t\t}\n\t\t\telse\n\t\t\t\tNoteAttack(\"below_launch_bar\");\n\t\t}\n"), "below the bar = the launch if was not taken");
		}

		[Test]
		public void TheUnitBuilderNamesItsGateAndEveryPickOutcome()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			foreach (var reason in new[] { "held", "held_by_base_builder", "open" })
				Assert.That(u, Does.Contain("NoteProductionGate(\"" + reason + "\""), reason);
			Assert.That(u, Does.Contain("NoteProductionGate(\"cash_floor\", BotPersonalityLeads.Scaled(Info.ProductionMinCashRequirement, cashLean));"));

			// Fable F1: the pick records live in plain wrappers (PickNone/PickRefuse/PickAccept/PickEmpty), never in the DEV-only PickTrace* methods.
			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.PickTrace.cs"), Does.Not.Contain("NotePick("));
			Assert.That(u, Does.Not.Contain("\tPickTraceNone(").And.Not.Contain("\tPickTraceRefuse(").And.Not.Contain("\tPickTraceAccept(").And.Not.Contain("\tPickTraceEmpty("));
		}

		[Test]
		public void TheLogNeverResolvesALatchOrDrawsARandomNumber()
		{
			var unitLog = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs");
			var squadLog = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.DecisionLog.cs");
			var spLog = Source("mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.DecisionLog.cs");
			var observer = Source("mods/Cameo/Traits/BotModules/BuildQueueDecisionObserver.cs");
			foreach (var text in new[] { unitLog, squadLog, spLog, observer })
			{
				Assert.That(text, Does.Not.Contain(".Off("));
				Assert.That(text, Does.Not.Contain("random"));
				Assert.That(text, Does.Not.Contain("QueueOrder"));
			}

			Assert.That(unitLog, Does.Not.Contain(".PauseUnitProduction"), "the logger must not repeat a gameplay vote (ChatGPT RECOVERY_04)");
			Assert.That(unitLog, Does.Not.Contain("FairService)").And.Not.Contain("NoUnitFloorOn)").And.Not.Contain("UnitMixOn)"));
			Assert.That(spLog, Does.Not.Contain("Active)").And.Not.Contain("Active ?"));
		}

		[Test]
		public void SupportPowerChoicesAreLoggedWithoutMovingThePins()
		{
			var m = Source("mods/Cameo/Traits/BotModules/SupportPowerSliceBotModule.cs");
			Assert.That(m, Does.Contain("NoteSupportPower(sp, \"no_cash\", null, decision);"));
			Assert.That(m, Does.Contain("NoteSupportPower(sp, \"no_target\", run, decision);"));
			Assert.That(m, Does.Contain("{ SuppressVisualFeedback = true, ExtraData = uint.MaxValue });\n\t\t\t\tNoteSupportPower(sp, \"fired\", run, decision);"));
		}

		[Test]
		public void TheQueueSeamStaysOffUnlessTheLogRuns()
		{
			var manager = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(manager, Does.Contain("TraitsImplementing<IBotBuildQueueObserver>().Where(o => o.ObservesQueueTransitions).ToArray();"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/BuildQueueDecisionObserver.cs"),
				Does.Contain("public bool ObservesQueueTransitions => self.Owner.IsBot && hub?.Decisions.Enabled == true;"));
			Assert.That(Source("packaging/player.yaml"), Does.Contain("\tBuildQueueDecisionObserver:\n"));
		}

		[Test]
		public void SeatsCarryDifficultyAndTheLearnedSnapshotAndAreWrittenAgainAtTheEnd()
		{
			var sink = Source("mods/Cameo/Traits/BotDecisionLogSink.cs");
			Assert.That(sink, Does.Contain(".Int(\"difficulty_rank\", BotDifficultyLadder.RankOf(p))"));
			Assert.That(sink, Does.Contain(".Str(\"learned_hash\", hash.Length > 16 ? hash[..16] : hash));"));
			var installer = Source("mods/Cameo/Traits/BotDecisionLogInstaller.cs");
			Assert.That(installer, Does.Contain("t => FinalRecords(world, t)"));
			Assert.That(installer, Does.Contain("sink.WriteSeats(world, tick, \"seat_final\");"));
		}
	}
}
