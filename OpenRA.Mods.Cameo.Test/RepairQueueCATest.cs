#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class RepairQueueCATest
	{
		[Test]
		public void FiveHundredUnitsOnOneFootprintDepotAllQueueAndEachIsServedOnce()
		{
			var ledger = new RepairDepotLedger(7, false);
			const int N = 500;
			for (var i = 1; i <= N; i++)
				Assert.That(ledger.Enqueue((uint)i, 100, 1), Is.True);

			Assert.That(ledger.Count, Is.EqualTo(N));
			Assert.That(ledger.Enqueue(1, 101, 1), Is.False, "re-enqueue is a no-op");
			Assert.That(ledger.Entries.Select(e => e.Slot).Distinct().Count(), Is.EqualTo(N), "every waiter has its own wait slot");

			var served = new List<uint>();
			var tick = 200;
			while (ledger.Count > 0)
			{
				var head = ledger.Promote(tick, 100000, e => (int)e.UnitId);
				Assert.That(head, Is.Not.Null, "a waiter always gets the pad while the queue is not empty");
				var done = head.UnitId;
				served.Add(done);
				var result = ledger.Step(tick + 1, 100000, 0, e => e.UnitId == done ? RepairUnitState.Repaired : RepairUnitState.Active);
				Assert.That(result.Repaired, Does.Contain(done));
				tick += 2;
			}

			Assert.That(served.Count, Is.EqualTo(N));
			Assert.That(served.Distinct().Count(), Is.EqualTo(N), "no unit is served twice or dropped");
		}

		[Test]
		public void PromotionPicksNearestEstimatedArrivalNotFifo()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 10, 1); // enqueued first, far away
			ledger.Enqueue(2, 11, 1); // enqueued later, close

			var eta = new Dictionary<uint, int> { [1] = 50, [2] = 5 };
			var head = ledger.Promote(12, 1000, e => eta[e.UnitId]);

			Assert.That(head.UnitId, Is.EqualTo(2u));
		}

		[Test]
		public void OverdueWaiterGoesFirstAheadOfNearerUnits()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);    // far, waited 1600 ticks
			ledger.Enqueue(2, 1500, 1); // close, waited 100 ticks

			var eta = new Dictionary<uint, int> { [1] = 90, [2] = 2 };
			var head = ledger.Promote(1600, 1500, e => eta[e.UnitId]);

			Assert.That(head.UnitId, Is.EqualTo(1u), "anti-starvation: the overdue waiter is promoted first");
		}

		[Test]
		public void OverduePromotedUnitSurvivesTheNextStepAndIsRepaired()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);    // overdue at tick 1600
			ledger.Enqueue(2, 1500, 1);

			var eta = new Dictionary<uint, int> { [1] = 90, [2] = 2 };
			Assert.That(ledger.Promote(1600, 1500, e => eta[e.UnitId]).UnitId, Is.EqualTo(1u));

			var next = ledger.Step(1601, 500, 0, e => RepairUnitState.Active);
			Assert.That(next.Rejoin, Is.Empty, "the pad clock started at promotion, so the overdue unit is not jammed at once");
			Assert.That(ledger.Active, Is.Not.Null);
			Assert.That(ledger.Active.UnitId, Is.EqualTo(1u));

			var done = ledger.Step(1700, 500, 0, e => e.UnitId == 1 ? RepairUnitState.Repaired : RepairUnitState.Active);
			Assert.That(done.Repaired, Is.EqualTo(new[] { 1u }), "the overdue unit gets its repair");
			Assert.That(ledger.Promote(1700, 1500, e => eta[e.UnitId]).UnitId, Is.EqualTo(2u));
		}

		[Test]
		public void PadHolderMakingProgressPastTheLimitIsKept()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Promote(10, 1000, e => 0);

			// health rises every 400 ticks: the pad clock restarts each time, so total time past the 500-tick limit is kept
			ledger.NoteProgress(1, 400);
			ledger.NoteProgress(1, 800);
			ledger.NoteProgress(1, 1200);
			ledger.NoteProgress(1, 1600);

			var result = ledger.Step(1700, 500, 0, e => RepairUnitState.Active);
			Assert.That(result.Rejoin, Is.Empty, "progress keeps the holder on the pad");
			Assert.That(ledger.Active.UnitId, Is.EqualTo(1u));
		}

		[Test]
		public void PadHolderWithoutProgressIsDroppedWhenItsClockRunsOut()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Enqueue(2, 100, 1);
			var eta = new Dictionary<uint, int> { [1] = 1, [2] = 2 };
			Assert.That(ledger.Promote(10, 1500, e => eta[e.UnitId]).UnitId, Is.EqualTo(1u));

			var before = ledger.Step(510, 500, 0, e => RepairUnitState.Active);
			Assert.That(before.Rejoin, Is.Empty, "500 ticks on the clock is still within the limit");

			var result = ledger.Step(511, 500, 300, e => RepairUnitState.Active);
			Assert.That(result.Rejoin, Is.EqualTo(new[] { 1u }), "no progress past the limit: the holder rejoins");
			Assert.That(ledger.Active, Is.Null, "the pad is free after the jam");
			Assert.That(ledger.Promote(511, 1500, e => eta[e.UnitId]).UnitId, Is.EqualTo(2u), "the next nearest waiter takes the pad");
		}

		[Test]
		public void JammedUnitCannotRequeueAtTheSameDepotUntilCooldownEnds()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Promote(10, 1500, e => 0);

			var result = ledger.Step(600, 500, 300, e => RepairUnitState.Active);
			Assert.That(result.Rejoin, Is.EqualTo(new[] { 1u }));

			Assert.That(ledger.CanEnqueue(1, 700), Is.False, "no immediate re-queue at the same depot");
			Assert.That(ledger.Enqueue(1, 899, 1), Is.False);
			Assert.That(ledger.Enqueue(1, 900, 1), Is.True, "the cooldown has ended");
		}

		[Test]
		public void WaiterTakesOverBeforeThePadWhenEtaIsLowerByTheMargin()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Promote(10, 1000, e => 0);
			ledger.Enqueue(2, 11, 1);

			var eta = new Dictionary<uint, int> { [1] = 50, [2] = 20 };
			Assert.That(ledger.Rebalance(20, 1000, 10, e => eta[e.UnitId]), Is.True, "20 + 10 margin < 50");
			Assert.That(ledger.Active.UnitId, Is.EqualTo(2u));
			var displaced = ledger.Entries.Single(e => e.UnitId == 1);
			Assert.That(displaced.Slot, Is.GreaterThanOrEqualTo(0), "the displaced unit is back in a wait slot");
			Assert.That(ledger.Entries.Count(e => e.Slot >= 0), Is.EqualTo(1));
		}

		[Test]
		public void NoSwapWhenTheEtaGainIsInsideTheMargin()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Promote(10, 1000, e => 0);
			ledger.Enqueue(2, 11, 1);

			var eta = new Dictionary<uint, int> { [1] = 50, [2] = 45 };
			Assert.That(ledger.Rebalance(20, 1000, 10, e => eta[e.UnitId]), Is.False, "45 + 10 is not below 50: hysteresis holds");
			Assert.That(ledger.Active.UnitId, Is.EqualTo(1u));
		}

		[Test]
		public void HolderOnThePadIsNeverSwappedOut()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Promote(10, 1000, e => 0);
			ledger.Enqueue(2, 11, 1);
			Assert.That(ledger.MarkOnPad(1, 20), Is.True);

			var eta = new Dictionary<uint, int> { [1] = 50, [2] = 1 };
			Assert.That(ledger.Rebalance(21, 1000, 0, e => eta[e.UnitId]), Is.False, "a unit already on the pad keeps it");
			Assert.That(ledger.Active.UnitId, Is.EqualTo(1u));
		}

		[Test]
		public void OverdueHolderIsNeverSwappedOut()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Enqueue(2, 1500, 1);
			Assert.That(ledger.Promote(1600, 1500, e => 0).UnitId, Is.EqualTo(1u));

			var eta = new Dictionary<uint, int> { [1] = 90, [2] = 1 };
			Assert.That(ledger.Rebalance(1601, 1500, 0, e => eta[e.UnitId]), Is.False, "an overdue holder is not swapped out");
			Assert.That(ledger.Active.UnitId, Is.EqualTo(1u));
		}

		[Test]
		public void OverdueWaiterTakesOverFromANearerHolderNotYetOnThePad()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 90, 1);
			ledger.Promote(100, 500, e => 0);
			ledger.Enqueue(2, 0, 1); // overdue at tick 600

			var eta = new Dictionary<uint, int> { [1] = 50, [2] = 999 };
			Assert.That(ledger.Rebalance(600, 500, 10, e => eta[e.UnitId]), Is.True);
			Assert.That(ledger.Active.UnitId, Is.EqualTo(2u), "anti-starvation applies to the swap too");
		}

		[Test]
		public void CancelledPadHolderIsReleasedAndNextIsPromoted()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Enqueue(2, 0, 1);

			var head = ledger.Promote(5, 1000, e => (int)e.UnitId);
			Assert.That(head.UnitId, Is.EqualTo(1u));
			head.ServiceTick = 5;

			var result = ledger.Step(40, 1000, 0, e => e.UnitId == 1 ? RepairUnitState.Cancelled : RepairUnitState.Active);

			Assert.That(result.Released, Is.EqualTo(new[] { 1u }));
			Assert.That(ledger.Promote(40, 1000, e => (int)e.UnitId).UnitId, Is.EqualTo(2u));
		}

		[Test]
		public void DepotDeathDrainsEveryUnitForReRoute()
		{
			var dead = new RepairDepotLedger(7, false);
			for (var i = 1; i <= 300; i++)
				dead.Enqueue((uint)i, 0, 1);

			dead.Promote(0, 1000, e => 0);
			var drained = dead.Drain();

			Assert.That(drained.Count, Is.EqualTo(300));
			Assert.That(dead.Count, Is.EqualTo(0));
			Assert.That(dead.Active, Is.Null);

			var alt = new RepairDepotLedger(8, false);
			foreach (var id in drained)
				Assert.That(alt.Enqueue(id, 1, 1), Is.True);

			Assert.That(alt.Count, Is.EqualTo(300), "every drained unit can be re-routed to another depot");
		}

		[Test]
		public void DirectLedgerNeverPromotesAndHasNoSlots()
		{
			var direct = new RepairDepotLedger(9, true);
			for (var i = 1; i <= 50; i++)
				direct.Enqueue((uint)i, 0, 1);

			Assert.That(direct.Entries.All(e => e.Slot < 0), Is.True);
			Assert.That(direct.Promote(0, 1000, e => 0), Is.Null);
			Assert.That(direct.Rebalance(0, 1000, 0, e => 0), Is.False);
			Assert.That(direct.Count, Is.EqualTo(50));
		}

		// _03 (Terra A_02 review): a jammed sole unit's cooldown survives pruning, so it cannot requeue at once.
		static RepairDepotRegistry JammedSoleUnitRegistry(out int jamTick)
		{
			var registry = new RepairDepotRegistry();
			var ledger = registry.Ledger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Promote(10, 1500, e => 0);
			Assert.That(ledger.Step(600, 500, 300, e => RepairUnitState.Active).Rejoin, Is.EqualTo(new[] { 1u }));
			jamTick = 600; // cooldown runs to 900
			return registry;
		}

		[Test]
		public void RegistryPruneKeepsTheCooldownOfAJammedSoleUnit()
		{
			var registry = JammedSoleUnitRegistry(out _);

			registry.Prune(610);

			Assert.That(registry.All().Count, Is.EqualTo(1), "the empty ledger stays while its cooldown is unexpired");
			Assert.That(registry.Ledger(7, false).CanEnqueue(1, 700), Is.False, "the reacquired ledger still refuses the jammed unit");
			Assert.That(registry.Ledger(7, false).Enqueue(1, 700, 1), Is.False);
		}

		[Test]
		public void RegistryReacquireAfterPruneStillBlocksUntilTheCooldownEnds()
		{
			var registry = JammedSoleUnitRegistry(out _);

			registry.Prune(700);
			Assert.That(registry.Ledger(7, false).Enqueue(1, 899, 1), Is.False, "still inside the cooldown after a prune");
			Assert.That(registry.Ledger(7, false).Enqueue(1, 900, 1), Is.True, "the cooldown has ended");
		}

		[Test]
		public void RegistryPruneExpiresTheCooldownAndDropsTheIdleLedger()
		{
			var registry = JammedSoleUnitRegistry(out _);

			registry.Prune(900);

			Assert.That(registry.All().Count, Is.EqualTo(0), "expired cooldown and empty ledger are dropped together");
			Assert.That(registry.Ledger(7, false).CooldownCount, Is.EqualTo(0), "a fresh ledger carries no stale cooldown");
		}

		[Test]
		public void ExpireCooldownsClearsOnlyTheEndedEntries()
		{
			var ledger = new RepairDepotLedger(7, false);
			ledger.Enqueue(1, 0, 1);
			ledger.Enqueue(2, 0, 1);
			ledger.Promote(10, 1500, e => (int)e.UnitId);
			ledger.Step(600, 500, 300, e => RepairUnitState.Active); // unit 1 jams, cooldown to 900
			ledger.Promote(600, 1500, e => (int)e.UnitId);
			ledger.Step(850, 200, 1400, e => RepairUnitState.Active); // unit 2 jams at 850, cooldown to 2250; unit 1's (900) is still live

			Assert.That(ledger.CooldownCount, Is.EqualTo(2));
			ledger.ExpireCooldowns(1000);

			Assert.That(ledger.CooldownCount, Is.EqualTo(1), "only the ended cooldown is cleared");
			Assert.That(ledger.CanEnqueue(1, 1000), Is.True);
			Assert.That(ledger.CanEnqueue(2, 1000), Is.False);
		}

		[Test]
		public void RegistryKeepsFootprintAndDirectLedgersApart()
		{
			var registry = new RepairDepotRegistry();
			registry.Ledger(7, false).Enqueue(1, 0, 1);
			registry.Ledger(7, true).Enqueue(2, 0, 1);

			Assert.That(registry.CountOf(7, false), Is.EqualTo(1));
			Assert.That(registry.CountOf(7, true), Is.EqualTo(1));
			Assert.That(registry.CountOf(8, false), Is.EqualTo(0));
		}
	}
}
