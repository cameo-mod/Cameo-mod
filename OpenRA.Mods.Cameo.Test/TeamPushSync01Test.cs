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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TEAM-PUSH-SYNC-01 (USER 2026-12-21): the pools are called to the rally, the push waits for the slowest seat, and every seat starts on one world tick.
	[TestFixture]
	public sealed class TeamPushSync01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoRoot()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root");
			return dir.FullName;
		}

		static string RepoFile(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative)).Replace("\r\n", "\n");

		[TestCase(0, 0, 90, true)]
		[TestCase(20, 18, 90, true)]
		[TestCase(20, 17, 90, false)]
		[TestCase(11, 0, 90, false)]
		public void ASeatIsReadyWhenItsShareStandsAtTheRally(int committed, int arrived, int percent, bool ready)
		{
			Assert.That(TeamPushSyncCA.SeatReady(committed, arrived, percent), Is.EqualTo(ready));
		}

		[TestCase(8, 0, 64)]
		[TestCase(8, 20, 64)]
		[TestCase(8, 120, 240)]
		public void ALargeBlobGetsRoomAtTheRally(int arriveCells, int blobUnits, int radiusSquared)
		{
			Assert.That(TeamPushSyncCA.RallyRadiusSquared(arriveCells, blobUnits), Is.EqualTo(radiusSquared));
		}

		[Test]
		public void TheBarrierWaitsThenGoesOrCancels()
		{
			Assert.That(TeamPushSyncCA.Decide(100, 700, 0, true), Is.EqualTo(TeamPushSyncCA.Verdict.Go), "everybody is there");
			Assert.That(TeamPushSyncCA.Decide(699, 700, 1, true), Is.EqualTo(TeamPushSyncCA.Verdict.Wait), "one seat is on its way");
			Assert.That(TeamPushSyncCA.Decide(700, 700, 1, true), Is.EqualTo(TeamPushSyncCA.Verdict.Go), "the wait is bounded");
			Assert.That(TeamPushSyncCA.Decide(699, 700, 0, false), Is.EqualTo(TeamPushSyncCA.Verdict.Wait), "too weak, time left");
			Assert.That(TeamPushSyncCA.Decide(700, 700, 1, false), Is.EqualTo(TeamPushSyncCA.Verdict.Cancel), "a wave that is too weak never goes");
		}

		[Test]
		public void TheBarrierEndsBeforeTheAgeLimitOfTheOrder()
		{
			Assert.That(TeamPushSyncCA.Deadline(1500, 600, 0, 3000, 100, true), Is.EqualTo(2100));
			Assert.That(TeamPushSyncCA.Deadline(2600, 600, 0, 3000, 100, true), Is.EqualTo(2900));
			Assert.That(TeamPushSyncCA.Deadline(2600, 600, 0, 3000, 100, false), Is.EqualTo(3200));
		}

		[TestCase(1009, TeamPushSyncCA.Step.Prepare)]
		[TestCase(1010, TeamPushSyncCA.Step.Start)]
		[TestCase(1011, TeamPushSyncCA.Step.Start)]
		[TestCase(1012, TeamPushSyncCA.Step.Expired)]
		[TestCase(1100, TeamPushSyncCA.Step.Expired)]
		public void ThePushedOrderIsPreparedAndThenStarted(int now, TeamPushSyncCA.Step step)
		{
			Assert.That(TeamPushSyncCA.StepAt(now, 1010, TeamPushSyncCA.LateStartTicks), Is.EqualTo(step));
			Assert.That(TeamPushSyncCA.StepAt(now, -1, TeamPushSyncCA.LateStartTicks), Is.EqualTo(TeamPushSyncCA.Step.None), "no start tick set");
		}

		// Sol F1: the last order of a full queue, by the bot's own cap and share per tick.
		[Test]
		public void AFullOrderQueueStillSendsTheStartWithinTheBound()
		{
			var bot = new OpenRA.Mods.Cameo.Traits.ModularBotInfo();
			var ticks = 0;
			for (var left = bot.MaxQueuedOrders; left > 0; ticks++)
				left -= (left + bot.MinOrderQuotientPerTick - 1) / bot.MinOrderQuotientPerTick;

			Assert.That(ticks, Is.EqualTo(TeamPushSyncCA.QueueDrainTicks));
			Assert.That(TeamPushSyncCA.LateStartTicks + ticks, Is.LessThanOrEqualTo(TeamPushSyncCA.MaxStartDelayTicks));
		}

		// The bound above holds only while no action budget defers orders and nobody overrides the queue. A budget for the bots, or an override, must fail here first.
		[Test]
		public void NoActionBudgetOrQueueOverrideCanStretchTheBound()
		{
			var lines = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "mods/cameo"), "*.yaml", SearchOption.AllDirectories)
				.SelectMany(f => File.ReadLines(f)).Select(l => l.Split('#')[0].Trim()).ToList();

			Assert.That(lines.Count(l => l.StartsWith("HumanPaceBotModule", StringComparison.Ordinal)), Is.EqualTo(1), "one action budget, for every bot");
			Assert.That(lines.Where(l => l.StartsWith("ActionsPerWindow:", StringComparison.Ordinal)), Is.EqualTo(new[] { "ActionsPerWindow: 0" }), "0 = unlimited");
			Assert.That(lines.Where(l => l.StartsWith("MaxActionsPerTick:", StringComparison.Ordinal)), Is.EqualTo(new[] { "MaxActionsPerTick: 0" }), "0 = unlimited");
			Assert.That(lines.Any(l => l.StartsWith("MaxQueuedOrders:", StringComparison.Ordinal) || l.StartsWith("MinOrderQuotientPerTick:", StringComparison.Ordinal)), Is.False);
		}

		// Sol, _04 review: an all-in seat first ticks 26 ticks after the start, a fire response holds its whole squad, and the response ends later. The squad is then free and of wave
		// size, but this seat never started, so the units go back to the pool.
		[Test]
		public void AMissedSeatNeverSendsTheOldWaveWhenAFireResponseEnds()
		{
			const int Epoch = 1010;
			Assert.That(TeamPushSyncCA.StepAt(Epoch + 26, Epoch, TeamPushSyncCA.LateStartTicks), Is.EqualTo(TeamPushSyncCA.Step.Expired));
			Assert.That(TeamPushSyncCA.MayFollow(seatStarted: false, allIn: true, waveSized: true), Is.False, "free again at epoch + 30");
			Assert.That(TeamPushSyncCA.MayFollow(seatStarted: false, allIn: false, waveSized: true), Is.False);
			Assert.That(TeamPushSyncCA.MayFollow(seatStarted: true, allIn: false, waveSized: true), Is.True, "a seat that started may follow with a wave");
			Assert.That(TeamPushSyncCA.MayFollow(seatStarted: true, allIn: true, waveSized: false), Is.True);
			Assert.That(TeamPushSyncCA.MayFollow(seatStarted: true, allIn: false, waveSized: false), Is.False);

			var sync = RepoFile(Bots + "SquadManagerBotModuleCA.TeamPushSync.cs");
			var expired = Part(sync, "case TeamPushSyncCA.Step.Expired:", "TeamPushSyncMissed(order, now);");
			Assert.That(expired, Does.Contain("teamPushSyncMissed = order;").And.Not.Contain("teamPushSyncStarted"), "a missed start is not a start");
			var late = Part(sync, "internal bool TeamPushSyncKeeps(", "void TeamPushSyncPoolChanged()");
			Assert.That(late, Does.Contain("TeamPushSyncCA.MayFollow(ReferenceEquals(teamPushSyncStarted, order), order.AllIn, waveSized)"));
			Assert.That(late, Does.Contain("TeamPushSyncToPool(order, squad, free, \"push_sync_late\");"), "else back to the pool");
		}

		// Sol F1: a seat whose module is off from tick 1005 and on again at the given tick.
		[TestCase(1008, TeamPushSyncCA.Step.Start)]
		[TestCase(1013, TeamPushSyncCA.Step.Expired)]
		[TestCase(1090, TeamPushSyncCA.Step.Expired)]
		public void ASeatDisabledOverTheStartNeverStartsAlone(int enabledAt, TeamPushSyncCA.Step settledBy)
		{
			var step = TeamPushSyncCA.Step.None;
			for (var tick = 1000; tick < 1200 && step is TeamPushSyncCA.Step.None or TeamPushSyncCA.Step.Prepare; tick++)
				if (tick < 1005 || tick >= enabledAt)
					step = TeamPushSyncCA.StepAt(tick, 1010, TeamPushSyncCA.LateStartTicks);

			Assert.That(step, Is.EqualTo(settledBy));
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.TeamPushSync.cs"), Does.Contain("\t\t\t\t\tTeamPushSyncMissed(order, now);\n"), "a missed start returns the units to the pool");
		}

		// Sol F1: three seats whose bot visits are 7 ticks apart in phase. The start is asked on every world tick, so the visit phase does not matter.
		[Test]
		public void SeatsWithStaggeredVisitsStartOnTheSameWorldTick()
		{
			const int Epoch = 1010;
			var starts = new int[3];
			var visitsAtStart = 0;
			for (var seat = 0; seat < 3; seat++)
			{
				starts[seat] = -1;
				for (var tick = 1000; tick < 1100 && starts[seat] < 0; tick++)
				{
					if (TeamPushSyncCA.StepAt(tick, Epoch, 100) != TeamPushSyncCA.Step.Start)
						continue;

					starts[seat] = tick;
					if (tick % 21 == seat * 7)
						visitsAtStart++;
				}
			}

			Assert.That(starts, Is.All.EqualTo(Epoch));
			Assert.That(visitsAtStart, Is.LessThan(3), "the seats are not all visited on the start tick");
		}

		// Sol F1: no squad is left for a later pass, whatever the number of squads.
		[TestCase(1)]
		[TestCase(8)]
		[TestCase(9)]
		[TestCase(37)]
		public void EverySquadIsPreparedBeforeTheStartTick(int squads)
		{
			var prepared = 0;
			var largest = 0;
			for (var ticksLeft = 9; ticksLeft >= 1; ticksLeft--)
			{
				var slice = TeamPushSyncCA.SliceSize(squads - prepared, ticksLeft);
				largest = Math.Max(largest, slice);
				prepared += slice;
			}

			Assert.That(prepared, Is.EqualTo(squads));
			Assert.That(largest, Is.EqualTo((squads + 8) / 9), "spread evenly");
			Assert.That(TeamPushSyncCA.SliceSize(squads, 0), Is.EqualTo(squads), "nothing prepared yet at the start tick: all of them");
		}

		// Sol F3: 40 is the budget of one tick, not the size of the call.
		[Test]
		public void ACallOfMoreThanFortyUnitsGoesOnUntilEveryUnitWasOffered()
		{
			var pool = Enumerable.Range(1, 95).Select(i => (uint)i).ToList();
			var refused = new HashSet<uint> { 3, 50 };
			var offered = new HashSet<uint>();
			var sizes = new List<int>();
			var done = false;
			for (var tick = 0; tick < 10 && !done; tick++)
			{
				var batch = new List<uint>();
				done = TeamPushSyncCA.NextBatch(pool, id => id, offered, 40, batch);
				sizes.Add(batch.Count);

				// A taken unit leaves the pool; a refused one stays in it and is not offered again.
				pool.RemoveAll(id => batch.Contains(id) && !refused.Contains(id));
			}

			Assert.That(done, Is.True);
			Assert.That(sizes, Is.EqualTo(new[] { 40, 40, 15 }));
			Assert.That(offered, Has.Count.EqualTo(95));
			Assert.That(pool, Is.EquivalentTo(refused));
		}

		// Sol F3: a seat that has not answered the call is waited for at every check, and the deadline still ends the wait.
		[Test]
		public void ASkippedSeatIsWaitedForUntilItAnswersOrTheDeadlineComes()
		{
			for (var now = 100; now < 700; now += 100)
			{
				var waited = TeamPushSyncCA.WaitsFor(false, true, false, 12) ? 1 : 0;
				Assert.That(TeamPushSyncCA.Decide(now, 700, waited, true), Is.EqualTo(TeamPushSyncCA.Verdict.Wait));
			}

			Assert.That(TeamPushSyncCA.Decide(700, 700, 1, true), Is.EqualTo(TeamPushSyncCA.Verdict.Go), "bounded");
			Assert.That(TeamPushSyncCA.WaitsFor(false, false, true, 0), Is.True, "answered, units still walking");
			Assert.That(TeamPushSyncCA.WaitsFor(false, true, true, 5), Is.False, "answered; the pool holds new production");
			Assert.That(TeamPushSyncCA.WaitsFor(false, true, false, 0), Is.False, "nothing to call");
			Assert.That(TeamPushSyncCA.WaitsFor(true, false, false, 12), Is.False, "a defending seat is never waited for");
		}

		[Test]
		public void ANewCallForgetsTheOldAnswers()
		{
			var order = new TeamLeadOrder(1, "a", WPos.Zero, WPos.Zero, 0, 0);
			order.OpenSync(400);
			order.AcknowledgeSync("seat");
			Assert.That(order.SyncAcknowledged("seat"), Is.True);
			Assert.That(order.SyncAcknowledged("other"), Is.False);
			order.OpenSync(500);
			Assert.That(order.SyncAcknowledged("seat"), Is.True, "the same call");
			order.Promote(900, WPos.Zero, 0);
			order.OpenSync(1300);
			Assert.That(order.SyncAcknowledged("seat"), Is.False);
		}

		[Test]
		public void ANewGatherPhaseOpensANewBarrier()
		{
			var order = new TeamLeadOrder(1, "a", WPos.Zero, WPos.Zero, 0, 0);
			Assert.That(order.SyncOpenTick, Is.EqualTo(-1));
			Assert.That(order.OpenSync(400), Is.True);
			Assert.That(order.OpenSync(500), Is.False);
			Assert.That(order.SyncOpenTick, Is.EqualTo(400));
			order.Promote(900, WPos.Zero, 0);
			Assert.That(order.OpenSync(1300), Is.True);
			Assert.That(order.SyncOpenTick, Is.EqualTo(1300));
		}

		[Test]
		public void NoPartOfThePushOrdersAUnitOnABetterRankedDuty()
		{
			// Sol F2: the rule does not know the order, so an all-in order has no way around it.
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.AllyDefend, false, false), Is.False);
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.OwnBaseDefend, false, false), Is.False);
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.OwnBaseDefend, true, false), Is.False);
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.GuardLend, false, false), Is.False, "a lend that never answered the call");
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.AllyDefend, false, true), Is.True, "an ended duty holds nothing");
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.TeamPush, false, false), Is.True);
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.AllIn, false, false), Is.True);
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.Idle, false, false), Is.True);
			Assert.That(TeamPushSyncCA.MayOrder(ArmyDuty.None, false, false), Is.True);
		}

		[Test]
		public void EveryPushSetsTheSharedStartTickAndTheEveryTickPathRunsIt()
		{
			var lead = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead.Split("order.PushTick = now;").Length - 1, Is.EqualTo(3), "the push sites");
			Assert.That(lead.Split("TeamPushSyncSchedule(order, now);").Length - 1, Is.EqualTo(3), "each one sets the start tick");

			var sync = RepoFile(Bots + "SquadManagerBotModuleCA.TeamPushSync.cs");
			Assert.That(sync, Does.Contain("public partial class SquadManagerBotModuleCA : ITick").And.Contain("void ITick.Tick(Actor self)"), "the world tick, not the bot visit");
			var start = Part(sync, "void TeamPushSyncStart(", "internal bool TeamPushSyncKeeps(");
			Assert.That(start, Does.Contain("new Order(\"AttackMove\"").And.Not.Contain("FindClosestEnemy("), "the start tick orders and never scans");
		}

		static string Part(string source, string from, string to)
		{
			var start = source.IndexOf(from, StringComparison.Ordinal);
			var end = source.IndexOf(to, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), from);
			Assert.That(end, Is.GreaterThan(start), to);
			return source[start..end];
		}

		// Sol F2: one gate for the call, the units near the rally, the start and the late squads.
		[Test]
		public void EveryRouteAsksTheSameGate()
		{
			var sync = RepoFile(Bots + "SquadManagerBotModuleCA.TeamPushSync.cs");
			var gate = Part(sync, "bool TeamPushSyncMayOrder(", "bool TeamPushSyncIsAbsent(");
			Assert.That(gate, Does.Contain("BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner) || FireUnitsOwn(unit)").And.Contain("TeamPushSyncCA.MayOrder("));

			const string Asked = "TeamPushSyncMayOrder(u.Actor, leases)";
			Assert.That(Part(sync, "TeamPushSyncPool()", "sealed class PushSyncSeat"), Does.Contain(Asked), "the pool of the call and of the units near the rally");
			Assert.That(Part(sync, "TeamPushSyncTake(TeamLeadOrder order", "void TeamPushSyncPrepare("), Does.Contain(Asked), "the take");
			Assert.That(Part(sync, "void TeamPushSyncStartSquad(", "void TeamPushSyncToPool("), Does.Contain(Asked), "the start");
			Assert.That(sync, Does.Not.Contain("DutyTakeSite."), "the weaker pool rule is not used");

			var late = Part(sync, "internal bool TeamPushSyncKeeps(", "void TeamPushSyncPoolChanged()");
			Assert.That(late, Does.Contain(Asked).And.Contain("ArmyWaveMinGroup(free.Count, free.Sum("), "held members do not count towards the late wave");
			Assert.That(late, Does.Not.Contain("SquadValueOf("));

			var gather = RepoFile(Bots + "Squads/States/TeamLeadGatherStateCA.cs");
			Assert.That(gather.IndexOf("manager.TeamPushSyncKeeps(owner, order)", StringComparison.Ordinal), Is.GreaterThan(0)
				.And.LessThan(gather.IndexOf("TeamLeadCA.GatherHoldsOnContact(", StringComparison.Ordinal)), "asked before the contact rule");
		}

		[Test]
		public void TheSwitchIsRegisteredAndArmedForTheSixPersonalities()
		{
			Assert.That(AblationIds.TeamPushSync, Is.EqualTo("team_push_sync_01"));
			Assert.That(new SquadManagerBotModuleCAInfo().TeamPushSync, Is.False);
			Assert.That(RepoFile("tools/ai/increment_switches.yaml"), Does.Contain("  team_push_sync_01: [sq_rank_enforce]").And.Contain("      TeamPushSync: true"));
			Assert.That(RepoFile("mods/cameo/ai/ai.yaml").Split("\t\tTeamPushSync: true\n").Length - 1, Is.EqualTo(6));
		}
	}
}
