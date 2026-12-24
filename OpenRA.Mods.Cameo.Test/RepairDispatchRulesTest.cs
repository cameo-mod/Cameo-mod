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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// REPAIR-USE-01 (B_04, B_05): the rules of the repair queue, and source pins for the parts that need actors.
	[TestFixture]
	public class RepairDispatchRulesTest
	{
		const string Dispatch = "OpenRA.Mods.CA/Traits/BotModules/RepairDispatchCA.cs";
		const string Manager = "OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs";
		const string Handover = "OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.RepairHandover.cs";
		const string StateBase = "OpenRA.Mods.CA/Traits/BotModules/Squads/States/StateBaseCA.cs";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text.Substring(start, end - start);
		}

		// ---- the order of the queue

		[Test]
		public void ArrivalTimeIsDistanceOverSpeed()
		{
			Assert.That(RepairEta.Ticks(2000, 100), Is.EqualTo(20));
			Assert.That(RepairEta.Ticks(501, 10), Is.EqualTo(51), "a partial tick rounds up");
			Assert.That(RepairEta.Ticks(0, 10), Is.EqualTo(0));
			Assert.That(RepairEta.Ticks(100, 0), Is.EqualTo(RepairEta.Never), "a unit that cannot move never arrives");
		}

		[Test]
		public void TheEarliestArrivalTakesThePadAndAChangedEstimateChangesTheOrder()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Enqueue(2, 5, 1);
			var eta = new Dictionary<uint, int> { [1] = RepairEta.Ticks(5000, 10), [2] = RepairEta.Ticks(20000, 100) };

			Assert.That(ledger.Promote(10, 1500, e => eta[e.UnitId]).UnitId, Is.EqualTo(2u), "the fast far unit arrives first");

			eta[2] = RepairEta.Ticks(20000, 10);
			Assert.That(ledger.Rebalance(20, 1500, 40, e => eta[e.UnitId]), Is.True, "it was slowed down");
			Assert.That(ledger.Active.UnitId, Is.EqualTo(1u));
		}

		// ---- the squad share

		[Test]
		public void UnitsAlreadyAwayUseUpTheSquadShare()
		{
			Assert.That(RepairSquadShare.Left(10, 0, 30), Is.EqualTo(3));
			Assert.That(RepairSquadShare.Left(8, 2, 30), Is.EqualTo(1), "two of ten are away");
			Assert.That(RepairSquadShare.Left(7, 3, 30), Is.EqualTo(0));
			Assert.That(RepairSquadShare.Left(2, 6, 30), Is.EqualTo(0), "never below zero");
			Assert.That(RepairSquadShare.Left(1, 0, 5), Is.EqualTo(1), "one unit may always go");
			Assert.That(RepairSquadShare.Left(2, 1, 30), Is.EqualTo(0));
		}

		// ---- leaving

		[Test]
		public void AHitUnitIsNeverStoppedWhateverElseHappened()
		{
			foreach (var reason in Enum.GetValues<RepairRelease>())
				Assert.That(RepairExitRule.For(reason, true), Is.Not.EqualTo(RepairExitAction.Stop).And.Not.EqualTo(RepairExitAction.Reroute), reason.ToString());

			Assert.That(RepairExitRule.For(RepairRelease.Hit, true), Is.EqualTo(RepairExitAction.MoveAway));
			Assert.That(RepairExitRule.For(RepairRelease.Stale, true), Is.EqualTo(RepairExitAction.MoveAway));
			Assert.That(RepairExitRule.For(RepairRelease.None, true), Is.EqualTo(RepairExitAction.MoveAway), "hit after its depot was lost");
		}

		[Test]
		public void ALostDepotRoutesAgainAndAStuckUnitStops()
		{
			Assert.That(RepairExitRule.For(RepairRelease.None, false), Is.EqualTo(RepairExitAction.Reroute));
			foreach (var reason in new[] { RepairRelease.Stale, RepairRelease.Rejoin, RepairRelease.Stalled })
				Assert.That(RepairExitRule.For(reason, false), Is.EqualTo(RepairExitAction.Stop), reason.ToString());

			foreach (var reason in new[] { RepairRelease.Repaired, RepairRelease.Gone, RepairRelease.Preempted })
				Assert.That(RepairExitRule.For(reason, false), Is.EqualTo(RepairExitAction.Release), reason.ToString());
		}

		[Test]
		public void OnlyAUnitThatStaysIsActiveInTheLedger()
		{
			foreach (var reason in Enum.GetValues<RepairRelease>())
				Assert.That(RepairExitRule.StateOf(reason) == RepairUnitState.Active, Is.EqualTo(reason == RepairRelease.None), reason.ToString());
		}

		[Test]
		public void AHitUnitGoesOnToTheDepotOnlyWhileItIsStillOutside()
		{
			Assert.That(RepairExitRule.TowardDepot(true, RepairWaitSpot.LastRing + 1), Is.True);
			Assert.That(RepairExitRule.TowardDepot(true, RepairWaitSpot.LastRing), Is.False, "the fire is at the depot: home");
			Assert.That(RepairExitRule.TowardDepot(false, 50), Is.False, "no usable depot: home");
		}

		[Test]
		public void AnAlliedDepotServesAndAGoneOneDoesNot()
		{
			Assert.That(RepairDepotRule.Usable(true, false, true, true), Is.True);
			Assert.That(RepairDepotRule.Usable(true, false, true, false), Is.False);
			Assert.That(RepairDepotRule.Usable(true, true, true, true), Is.False);
			Assert.That(RepairDepotRule.Usable(true, false, false, true), Is.False);
			Assert.That(RepairDepotRule.Usable(false, false, true, true), Is.False);
		}

		[Test]
		public void PadAndStallLimits()
		{
			Assert.That(RepairPad.OnPad(512L * 512), Is.True);
			Assert.That(RepairPad.OnPad(513L * 513), Is.False);
			Assert.That(RepairStall.Stalled(100, 249), Is.False);
			Assert.That(RepairStall.Stalled(100, 250), Is.True);
			Assert.That(RepairOrderRule.NameFor(true), Is.EqualTo("RepairNear"));
			Assert.That(RepairOrderRule.NameFor(false), Is.EqualTo("Repair"));
		}

		// ---- the damage limit of a squad

		[TestCase(41, 100, 40, false)]
		[TestCase(40, 100, 40, true)]
		[TestCase(39, 100, 40, true)]
		[TestCase(4001, 10000, 40, false)]
		[TestCase(4000, 10000, 40, true)]
		[TestCase(99, 100, 40, false)]
		[TestCase(2000000000, 2100000000, 90, false)]
		[TestCase(0, 0, 40, false)]
		public void ASquadGivesAUnitUpOnlyAtOrBelowTheLearnedPercent(int hp, int maxHp, int percent, bool sent)
		{
			Assert.That(RepairThreshold.Reached(hp, maxHp, percent), Is.EqualTo(sent));
		}

		// ---- the budget

		[Test]
		public void TheBudgetRefillsEachTick()
		{
			var budget = new RepairTickBudget(2);
			Assert.That(budget.Take(5) && budget.Take(5), Is.True);
			Assert.That(budget.Has(5), Is.False);
			Assert.That(budget.Take(5), Is.False);
			Assert.That(budget.Has(6), Is.True);
			Assert.That(budget.Take(6), Is.True);
		}

		[Test]
		public void WithOneUnitOfWorkLeftOneUnitIsSettledAndTheRestWait()
		{
			var budget = new RepairTickBudget(3);
			budget.Take(1);
			budget.Take(1);
			var work = new RepairBacklog();
			work.AddBatch([10, 11, 12]);
			var handled = new List<uint>();

			Assert.That(work.Run(budget, 1, handled.Add), Is.EqualTo(1));
			Assert.That(handled, Is.EqualTo(new uint[] { 10 }));
			Assert.That(work.Count, Is.EqualTo(2), "still queued, not dropped");
			Assert.That(work.Run(budget, 1, handled.Add), Is.EqualTo(0));

			work.Run(budget, 2, handled.Add);
			Assert.That(handled, Is.EqualTo(new uint[] { 10, 11, 12 }));
		}

		[Test]
		public void TwoDepotsLostAtOnceAreWorkedOffInBoundedTicks()
		{
			var work = new RepairBacklog();
			work.AddBatch(Enumerable.Range(1, 300).Select(i => (uint)i).ToList());
			work.AddBatch(Enumerable.Range(301, 200).Select(i => (uint)i).ToList());
			work.AddBatch([]);
			work.Add(501);
			var budget = new RepairTickBudget(RepairDispatch.WorkPerTick);
			var handled = new List<uint>();
			var ticks = 0;
			while (work.Count > 0)
				Assert.That(work.Run(budget, ++ticks, handled.Add), Is.LessThanOrEqualTo(RepairDispatch.WorkPerTick));

			Assert.That(ticks, Is.EqualTo((501 + RepairDispatch.WorkPerTick - 1) / RepairDispatch.WorkPerTick));
			Assert.That(handled, Is.EqualTo(Enumerable.Range(1, 501).Select(i => (uint)i)), "in order, none lost, none twice");
		}

		[Test]
		public void WorkAddedWhileItRunsIsNotLost()
		{
			var work = new RepairBacklog();
			work.Add(1);
			var handled = new List<uint>();
			work.Run(new RepairTickBudget(10), 1, id =>
			{
				handled.Add(id);
				if (id < 3)
					work.Add(id + 1);
			});
			Assert.That(handled, Is.EqualTo(new uint[] { 1, 2, 3 }));
		}

		// ---- a hit on a queued unit

		[Test]
		public void AHitWaiterLeavesItsLedgerBeforeTheRoundReachesIt()
		{
			var registry = new RepairDepotRegistry();
			var round = new Queue<RepairDepotLedger>();
			for (var depot = 1u; depot <= 4; depot++)
			{
				var ledger = registry.Ledger(depot, false);
				for (var i = 1u; i <= 5; i++)
					ledger.Enqueue(100 * depot + i, 0, 1);

				ledger.Promote(1, 1500, e => (int)e.UnitId);
				round.Enqueue(ledger);
			}

			// The unit waits at the last depot of a round that has just begun, and it is hit twice in one tick.
			var last = registry.Ledger(4, false);
			var hits = new RepairBacklog();
			hits.AddOnce(403);
			hits.AddOnce(403);
			var settled = new List<uint>();
			hits.Run(new RepairTickBudget(5), 2, id =>
			{
				Assert.That(RepairLedgerExit.Take(last, id, 2), Is.True);
				settled.Add(id);
			});

			Assert.That(settled, Is.EqualTo(new uint[] { 403 }), "once, in the first tick");
			Assert.That(round, Has.Count.EqualTo(4), "no ledger of the round was needed");
			Assert.That(last.Contains(403), Is.False);
			Assert.That(last.Count, Is.EqualTo(4), "the others stay");
			Assert.That(last.Active.UnitId, Is.EqualTo(401u), "the pad holder stays");
			Assert.That(RepairLedgerExit.Take(last, 403, 3), Is.False, "a second time finds nothing");
			Assert.That(last.CanEnqueue(403, 3), Is.True, "a hit gives no jam cooldown");

			hits.AddOnce(403);
			Assert.That(hits.Count, Is.EqualTo(1), "a later hit is taken again");
		}

		[Test]
		public void AHitPadHolderFreesThePadHoweverLongItHeldIt()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Enqueue(2, 0, 1);
			ledger.Promote(1, 1500, e => (int)e.UnitId);

			Assert.That(RepairLedgerExit.Take(ledger, 2, 900000), Is.True);
			Assert.That(ledger.Active.UnitId, Is.EqualTo(1u), "taking a waiter out never judges the holder's pad time");
			Assert.That(RepairLedgerExit.Take(ledger, 1, 900000), Is.True);
			Assert.That(ledger.Active, Is.Null);
			Assert.That(ledger.HasCooldowns, Is.False);
		}

		[Test]
		public void EveryHitGoesToTheHitListAndIsSettledFirst()
		{
			var dispatch = RepoFile(Dispatch);
			Assert.That(Section(dispatch, "public static void NoteHit(", "static void MarkHit("), Does.Contain("\n\t\t\tMarkHit(s, e, unit.Owner, unit.World.WorldTick);"),
				"queued or not");
			Assert.That(Section(dispatch, "static void MarkHit(", "static bool Join("), Does.Contain("s.Hits.AddOnce(e.Id);"));

			var service = Section(dispatch, "public static void Service(", "static void TakeOffer(");
			Assert.That(service.IndexOf("s.Hits.Run(", StringComparison.Ordinal), Is.InRange(1, service.IndexOf("s.Leaving.Run(", StringComparison.Ordinal)));
			Assert.That(service.IndexOf("s.Leaving.Run(", StringComparison.Ordinal), Is.LessThan(service.IndexOf("DecideLedger(", StringComparison.Ordinal)));
			Assert.That(Section(dispatch, "static void Settle(", "static bool RouteAgain("), Does.Contain("RepairLedgerExit.Take(ledger, id, world.WorldTick);"));
		}

		// ---- the wait places

		[TestCase(1, 1)]
		[TestCase(3, 3)]
		[TestCase(4, 3)]
		[TestCase(9, 9)]
		[TestCase(12, 2)]
		public void EveryDepotSizeHasTheSameNumberOfPlacesAndKeepsItsWaysInClear(int width, int height)
		{
			var depot = new RepairRect(20, 30, 20 + width - 1, 30 + height - 1);
			var cells = Enumerable.Range(0, RepairWaitSpot.Count).Select(i => RepairWaitSpot.CellAt(depot, 0, 0, i)).ToList();

			Assert.That(cells.Distinct().Count(), Is.EqualTo(RepairWaitSpot.Count), "no place twice");
			foreach (var (x, y) in cells)
			{
				Assert.That(depot.Gap(x, y), Is.InRange(RepairWaitSpot.FirstRing, RepairWaitSpot.LastRing));
				Assert.That(x >= depot.Left && x <= depot.Right, Is.False, "not in line above or below");
				Assert.That(y >= depot.Top && y <= depot.Bottom, Is.False, "not in line left or right");
			}
		}

		[Test]
		public void PlacesOnTheHomeSideComeFirstAndCloseOnesBeforeFarOnes()
		{
			var depot = new RepairRect(20, 20, 22, 22);
			var half = RepairWaitSpot.Count / 2;

			// Home is straight to the left: both left corners first, then the right ones.
			var cells = Enumerable.Range(0, RepairWaitSpot.Count).Select(i => RepairWaitSpot.CellAt(depot, 0, 21, i)).ToList();
			Assert.That(cells.Take(half).All(c => c.X < depot.Left), Is.True);
			Assert.That(cells.Skip(half).All(c => c.X > depot.Right), Is.True);

			var gaps = cells.Take(half).Select(c => depot.Gap(c.X, c.Y)).ToList();
			Assert.That(gaps, Is.EqualTo(gaps.OrderBy(g => g)), "rings from the inside out");
		}

		[Test]
		public void TheGapIsMeasuredFromTheEdgeOfTheDepot()
		{
			var depot = new RepairRect(10, 10, 13, 12);
			Assert.That(depot.Gap(11, 11), Is.EqualTo(0));
			Assert.That(depot.Gap(14, 12), Is.EqualTo(1));
			Assert.That(depot.Gap(5, 20), Is.EqualTo(8));
		}

		// ---- the duty rule

		[Test]
		public void TheRepairPassTakesAttackersAndNeverDefendersOrResponders()
		{
			static string Refuse(ArmyDuty duty, bool stale = false) =>
				DutyTakeRule.Refuse(DutyTakeSite.Repair, ArmyDuty.Idle, false, DutyHold.NoSeq, new DutyHold(duty, DutyHold.NoSeq, false, 0), stale);

			foreach (var duty in new[] { ArmyDuty.TeamPush, ArmyDuty.StandaloneAttack, ArmyDuty.Raid, ArmyDuty.Idle })
				Assert.That(Refuse(duty), Is.Null, duty.ToString());

			Assert.That(Refuse(ArmyDuty.OwnBaseDefend), Is.EqualTo("defender"));
			Assert.That(Refuse(ArmyDuty.AllyDefend), Is.EqualTo("defender"));
			Assert.That(Refuse(ArmyDuty.OwnBaseDefend, true), Is.Null, "a stale claim holds nothing");
			Assert.That(Refuse(ArmyDuty.FireResponse), Is.EqualTo("fire_response"), "a responder is given up by its own response only");
		}

		// ---- source pins: the parts that need actors

		[Test]
		public void AFailedHandOverKeepsTheRetreatOrder()
		{
			var retreat = Section(RepoFile(StateBase), "protected static void Retreat(", "protected static UnitWposWrapper GetPathfindLeader(");
			Assert.That(retreat, Does.Contain("if (RepairDispatch.TryDispatch(squad, unit))\n\t\t\t\t\tfleeingUnits.Remove(unit);"));
			Assert.That(retreat, Does.Contain("if (queueRepair && !orderQueued)\n\t\t\t\t\trepairUnits.Add(u.Actor);"), "the offer does not mark the unit as ordered");

			var send = Section(RepoFile(Dispatch), "public static bool TryDispatch(", "public static int ShareLeft(");
			var share = send.IndexOf("ShareLeft(squad, unit.Owner) <= 0", StringComparison.Ordinal);
			var join = send.IndexOf("if (!Join(s, squad, unit))\n\t\t\t\treturn false;", StringComparison.Ordinal);
			var leave = send.IndexOf("HandOverForRepair(squad, member);", StringComparison.Ordinal);
			var limit = send.IndexOf("!IsBadlyDamaged(unit, SquadHealthPercent(unit.Owner))", StringComparison.Ordinal);
			Assert.That(limit, Is.InRange(1, share), "pass, retreat and fire response share the learned damage limit");
			Assert.That(share, Is.GreaterThan(0), "every squad route passes the share check");
			Assert.That(join, Is.GreaterThan(share));
			Assert.That(leave, Is.GreaterThan(join), "the unit leaves its squad only after the queue has it");
		}

		[Test]
		public void EverySquadRouteGoesThroughTheOneDoor()
		{
			var handover = RepoFile(Handover);
			Assert.That(handover, Does.Contain("dispatched = RepairDispatch.TryDispatch(squad, unit);"), "fire response");
			var pass = Section(handover, "void RepairSquadPass()", "static int RepairHealthPerMille(");
			Assert.That(pass.IndexOf("DutyMayTake(DutyTakeSite.Repair", StringComparison.Ordinal),
				Is.InRange(1, pass.IndexOf("RepairDispatch.TryDispatch(squad, actor)", StringComparison.Ordinal)), "the duty rule, then the queue");

			var again = Section(RepoFile(Dispatch), "static bool RouteAgain(", "static CPos? AwayCell(");
			Assert.That(again, Does.Not.Contain("Squad"), "a new route keeps the squad the unit counts for");
		}

		[Test]
		public void AHitReleasesHarvestersTooAndARepairIsNotAHit()
		{
			var respond = Section(RepoFile(Manager), "void IBotRespondToAttack.RespondToAttack(", "void RespondToAssetAttack(");
			Assert.That(respond, Does.Contain("if (e.Damage is { Value: > 0 } && FireEnemyHit(e)\n\t\t\t\t&& BotUnitLeases.Of(Player)?.LeaseOf(self) is { Purpose: BotLeasePurpose.Repair })\n\t\t\t\tNoteFireRepairHit(self);"));
			Assert.That(respond, Does.Contain("if (SquadFireOn && !FirePriorityAsset(self))\n\t\t\t\tRecordFireHit(self, e);"), "squad fire still leaves harvesters to the asset path");
		}

		[Test]
		public void TheRowsCarryATopic()
		{
			Assert.That(RepoFile(Dispatch), Does.Contain(".Str(\"topic\", \"unit_repair\")\n\t\t\t\t.Str(\"decision\", decision)"));
		}

		[Test]
		public void TheQueueTakesUnitsOnlyWhileItsModuleIsEnabled()
		{
			var module = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/UnitRepairBotModule.cs");
			Assert.That(module, Does.Contain("protected override void TraitEnabled(Actor self) => RepairDispatch.Register(player);"));
			Assert.That(module.Split("RepairDispatch.Register(").Length - 1, Is.EqualTo(1));
			Assert.That(module, Does.Contain("RepairDispatch.Unregister(self.Owner, leases);"));
		}

		[Test]
		public void AReleasedUnitWithoutASquadGoesBackToThePool()
		{
			// Disabling the module ends each lease. The squad manager's role pass then takes up every own unit that is in the world, not in
			// activeUnits and not leased by another module; the hand-over took the unit out of activeUnits.
			var drop = Section(RepoFile(Dispatch), "public static void Unregister(", "public static bool IsBusy(");
			Assert.That(drop, Does.Contain("BotMissionLease.EndExact(leases, a, LeaseOwner, BotLeasePurpose.Repair);"));
			Assert.That(RepoFile(Handover), Does.Contain("activeUnits.Remove(actor);\n\t\t\tfireUnits.Remove(actor);"));

			var manager = RepoFile(Manager);
			Assert.That(manager, Does.Contain("activeUnits.RemoveAll(unitCannotBeOrdered);\n\t\t\t\tFindNewUnits(bot);"), "every role pass");
			var intake = Section(manager, "void FindNewUnits(IBot bot)", "void CreateAttackForce(");
			Assert.That(intake, Does.Contain("!activeUnits.Contains(a) && a.IsInWorld && !FireUnitsOwn(a) &&\n\t\t\t\t\t!BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner));"));
			Assert.That(intake, Does.Contain("unitsHangingAroundTheBase.Add(new UnitWposWrapper(a));"));
		}

		[Test]
		public void BothKindsOfRepairBuildingNeedAPath()
		{
			var find = Section(RepoFile(Dispatch), "static Actor FindRepairTarget(", "static bool IsDirect(");
			Assert.That(find, Does.Contain("if (building != null && HasPathTo(unit, building))"));
			Assert.That(find, Does.Contain("return depot != null && HasPathTo(unit, depot) ? depot : null;"));
			Assert.That(find, Does.Contain("unit.TraitOrDefault<Mobile>() is not { } mobile\n"), "aircraft need none");
		}
	}
}
