#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-VALUE-02 H1 (HARV_VALUE_02 + addenda 02/04): pure classes only, no call site, no switch.
	[TestFixture]
	public class HarvValue02Test
	{
		static StarvationPolicy Policy(int release = 300) =>
			StarvationPolicy.FromCheapestHarvester(1400, releaseTicks: release);

		static StarvationState Poor(StarvationState s, StarvationPolicy p, long elapsed, long tick) =>
			EconStarvation.Step(s, p, IncomeReading.Rate, elapsed, tick, 0, 0, 500, false);

		// ---- the 13 reference tests (test 8 replaced: no 4000 ceiling) ----

		[Test]
		public void PovertyWithoutUnitAdmissionsRaisesPressure()
		{
			var p = Policy();
			var s = default(StarvationState);
			for (var t = 3500; t <= 6000; t += 500)
				s = Poor(s, p, 500, t);
			Assert.That(EconStarvation.Pressure(s, p), Is.GreaterThan(1000));
		}

		[Test]
		public void WorldTickPartitionGivesTheSameState()
		{
			var p = Policy();
			var a = Poor(default, p, 1000, 5000);
			var b = Poor(Poor(default, p, 500, 4500), p, 500, 5000);
			Assert.That(b, Is.EqualTo(a));
		}

		[Test]
		public void PersistentPovertyIsMonotoneAndSaturates()
		{
			var p = Policy();
			var s = default(StarvationState);
			var last = 0;
			for (var i = 0; i < 100; i++)
			{
				s = Poor(s, p, 500, 5000 + i * 500);
				var m = EconStarvation.Pressure(s, p);
				Assert.That(m, Is.GreaterThanOrEqualTo(last));
				last = m;
			}

			Assert.That(last, Is.EqualTo(4000));
			Assert.That(s.LowTicks, Is.EqualTo(6000));
		}

		[Test]
		public void OneDeliveryDoesNotReset()
		{
			var p = Policy(release: 1000);
			var s = Poor(Poor(default, p, 500, 5000), p, 500, 5500);
			var held = EconStarvation.Step(s, p, IncomeReading.Rate, 500, 6000, 5000, 9999, 500, false);
			Assert.That(held.LowTicks, Is.EqualTo(s.LowTicks));
			Assert.That(EconStarvation.Pressure(held, p), Is.EqualTo(EconStarvation.Pressure(s, p)));
		}

		[Test]
		public void RecoveryReleasesAfterHysteresis()
		{
			var p = Policy(release: 1000);
			var s = Poor(default, p, 500, 5000);
			s = EconStarvation.Step(s, p, IncomeReading.Rate, 500, 5500, 5000, 9999, 500, false);
			s = EconStarvation.Step(s, p, IncomeReading.Rate, 500, 6000, 5000, 9999, 500, false);
			Assert.That(s, Is.EqualTo(default(StarvationState)));
			Assert.That(EconStarvation.Pressure(s, p), Is.EqualTo(1000));
		}

		[Test]
		public void UnknownIsNotZeroOrRecovery()
		{
			var p = Policy();
			var s = Poor(default, p, 500, 5000);
			Assert.That(EconStarvation.Step(s, p, IncomeReading.Unknown, 500, 5500, 0, 0, 500, false), Is.EqualTo(s));
			Assert.That(EconStarvation.Step(default, p, IncomeReading.Unknown, 500, 5500, 0, 0, 500, false), Is.EqualTo(default(StarvationState)));
		}

		[Test]
		public void FractionalRateIsNotTruncated()
		{
			// 1 credit per 1000-tick horizon against a threshold of 1 credit per 500-tick window: low; 3 credits: not low.
			var p = new StarvationPolicy(1000, 1, 500, 300, 500, 4000, 0);
			Assert.That(EconStarvation.IsLow(p, 0, 1, 1000), Is.True);
			Assert.That(EconStarvation.IsLow(p, 0, 3, 1000), Is.False);
			Assert.That(EconStarvation.IsLow(p, 0, 2, 1000), Is.False);
		}

		[Test]
		public void WantedIsNotCappedAt4000()
		{
			Assert.That(HarvesterDemand.Wanted(6000, 1000, 1000, 1000), Is.EqualTo(6000));
			Assert.That(HarvesterDemand.Wanted(2500, 1000, 1000, 1000), Is.EqualTo(2500));
			Assert.That(HarvesterDemand.Wanted(6000, 4000, 1500, 1000), Is.EqualTo(36000));
			Assert.That(HarvesterDemand.Wanted(2_000_000_000L, 4000, 4000, 1000), Is.EqualTo(32_000_000_000L), "norm 2 billion, no overflow");
			Assert.That(HarvesterDemand.Wanted(long.MaxValue, int.MaxValue, long.MaxValue, long.MaxValue), Is.EqualTo(long.MaxValue));
		}

		static DemandInput Input(long wanted = 8000, long committed = 0, long next = 1400, int m = 2000, bool stock = true,
			long same = 1, long newField = 1, bool refRes = false, bool expRes = false) =>
			new(wanted, committed, next, m, 1500, stock, same, newField, refRes, expRes);

		[Test]
		public void NoHarvestableStockGivesNoHarvesterDemandButExpansion()
		{
			var s = HarvesterDemand.Signals(Input(stock: false));
			Assert.That(s.Harvester, Is.False);
			Assert.That(s.Expansion, Is.True);
		}

		[Test]
		public void HarvesterRefineryAndExpansionRiseTogether()
		{
			var calm = HarvesterDemand.Signals(Input(m: 1000, wanted: 1000, committed: 1000));
			Assert.That(calm.Harvester || calm.Refinery || calm.Expansion, Is.False);
			var pressed = HarvesterDemand.Signals(Input(m: 3000));
			Assert.That(pressed.Harvester && pressed.Refinery && pressed.Expansion, Is.True);
		}

		[Test]
		public void PendingValueConsumesHeadroom()
		{
			Assert.That(HarvesterDemand.Signals(Input(wanted: 4000, committed: 2000)).Harvester, Is.True);
			Assert.That(HarvesterDemand.Signals(Input(wanted: 4000, committed: 3000)).Harvester, Is.False);
			Assert.That(HarvesterDemand.Signals(Input(wanted: 4000, committed: 9000)).Headroom, Is.EqualTo(0));
		}

		[Test]
		public void NoDuplicateReservations()
		{
			var s = HarvesterDemand.Signals(Input(refRes: true, expRes: true));
			Assert.That(s.Refinery, Is.False);
			Assert.That(s.Expansion, Is.False);
		}

		[Test]
		public void NoPositiveGainNoSignal()
		{
			var s = HarvesterDemand.Signals(Input(same: 0, newField: 0));
			Assert.That(s.Refinery, Is.False);
			Assert.That(s.Expansion, Is.False);
		}

		// ---- added: ledger, B4, Ftravel, Fprod, shorten trip ----

		[Test]
		public void LoneHarvesterOnALongTripReadsItsCycleNotTheWindow()
		{
			var l = new HarvestIncomeLedger(500);
			for (var t = 0; t <= 9000; t += 100)
			{
				if (t > 0 && t % 1200 == 0)
					l.AddDelivery(t, 700, 20, 20);
				l.Sample(t, 1, 0);
			}

			var h = l.Horizon(9000);
			var cycle = HarvestIncomeLedger.CycleTicks(h);
			Assert.That(cycle, Is.InRange(1000, 1500), "not 500");
			Assert.That(h.WeightedMilli, Is.GreaterThanOrEqualTo(HarvestIncomeLedger.NMinMilli));
		}

		[Test]
		public void HalfLoadCountsHalfAndWeightIsClamped()
		{
			Assert.That(HarvestIncomeLedger.WeightMilli(5, 10), Is.EqualTo(500));
			Assert.That(HarvestIncomeLedger.WeightMilli(30, 10), Is.EqualTo(1000));
			Assert.That(HarvestIncomeLedger.WeightMilli(0, 10), Is.EqualTo(0));
			Assert.That(HarvestIncomeLedger.WeightMilli(5, 0), Is.EqualTo(0));
		}

		[Test]
		public void AHarvesterLostMidWindowCountsOnlyForItsLife()
		{
			var l = new HarvestIncomeLedger(500);
			l.Sample(0, 2, 0);
			l.Sample(250, 1, 0);
			l.Sample(500, 1, 0);
			Assert.That(l.Horizon(500).HarvesterTicks, Is.EqualTo(250 * 2 + 250 * 1));
		}

		[Test]
		public void TheRingForgetsWindowsOlderThanItsLength()
		{
			var l = new HarvestIncomeLedger(500);
			l.AddDelivery(0, 700, 20, 20);
			Assert.That(l.Horizon(1000).WeightedMilli, Is.EqualTo(1000));
			Assert.That(l.Horizon(500 * 30).WeightedMilli, Is.EqualTo(0));
		}

		[Test]
		public void ADeliveryIsOnlyTheEventAndAGapIsNotMeasured()
		{
			var l = new HarvestIncomeLedger(500);
			l.Sample(0, 1, 0);
			Assert.That(l.GapTicks(3000), Is.EqualTo(3000));
			l.Sample(3000, 1, 0);
			Assert.That(l.Horizon(3000).MeasuredTicks, Is.EqualTo(0));
			Assert.That(EconStarvation.Classify(true, 3000, 500, false, false, true), Is.EqualTo(IncomeReading.Unknown));
		}

		[Test]
		public void NoDeliveryStatesFollowTheB4Table()
		{
			Assert.That(EconStarvation.Classify(true, 500, 500, false, false, false), Is.EqualTo(IncomeReading.Low));
			Assert.That(EconStarvation.Classify(true, 500, 500, false, true, true), Is.EqualTo(IncomeReading.Low));
			Assert.That(EconStarvation.Classify(true, 500, 500, false, false, true), Is.EqualTo(IncomeReading.Unknown));
			Assert.That(EconStarvation.Classify(false, 500, 500, true, true, true), Is.EqualTo(IncomeReading.Unknown));
			Assert.That(EconStarvation.Classify(true, 2001, 500, true, true, true), Is.EqualTo(IncomeReading.Unknown));
			Assert.That(EconStarvation.Classify(true, 500, 500, true, false, true), Is.EqualTo(IncomeReading.Rate));
		}

		[Test]
		public void GraceDelaysAccumulationButNotWithoutARefinery()
		{
			var p = Policy();
			var inGrace = EconStarvation.Step(default, p, IncomeReading.Low, 500, 1000, 0, 0, 500, false);
			Assert.That(inGrace.LowTicks, Is.EqualTo(0));
			var noRefinery = EconStarvation.Step(default, p, IncomeReading.Low, 500, 1000, 0, 0, 500, true);
			Assert.That(noRefinery.LowTicks, Is.EqualTo(500));
		}

		[Test]
		public void WantedDoesNotDependOnCashAndFtravelScalesWithTheCycle()
		{
			Assert.That(HarvesterDemand.Wanted(4000, 2000, 1000, 1000), Is.EqualTo(8000));
			Assert.That(HarvesterDemand.Ftravel(1200, 0, 1200), Is.EqualTo(1000));
			Assert.That(HarvesterDemand.Ftravel(2400, 0, 1200), Is.EqualTo(2000));
			Assert.That(HarvesterDemand.Ftravel(0, 0, 1200), Is.EqualTo(1000), "unknown");
			Assert.That(HarvesterDemand.Ftravel(1200, 0, 0), Is.EqualTo(1000), "unknown reference");
		}

		[Test]
		public void DockWaitDoesNotRaiseFtravel()
		{
			// the same field and distance: more harvesters only lengthen the wait, the cycle grows by it, Ftravel stays flat
			var flat = HarvesterDemand.Ftravel(1200, 0, 1200);
			Assert.That(HarvesterDemand.Ftravel(1500, 300, 1200), Is.EqualTo(flat));
			Assert.That(HarvesterDemand.Ftravel(2400, 1200, 1200), Is.EqualTo(flat));
		}

		[Test]
		public void FallingReturnHoldsAtTheGateFactorAndTheReferenceDoesNotFollow()
		{
			var f = new HarvesterProductivityReference(500);
			long t = 0;
			for (var i = 0; i < 4; i++, t += 500)
				f.Observe(t, 1000, 500, 7, 800);
			Assert.That(f.Fprod, Is.EqualTo(1000));
			var fell = 0;
			for (var i = 0; i < 20; i++, t += 500)
			{
				var v = f.Observe(t, 500, 500, 7, 800);
				if (i >= 1)
				{
					Assert.That(v, Is.EqualTo(625), "window " + i);
					fell++;
				}
			}

			Assert.That(fell, Is.EqualTo(19));
			Assert.That(f.Reference, Is.EqualTo(1000));
		}

		[Test]
		public void TheHistoryReseedsAfterTheMaximumAgeAndOnAFieldChange()
		{
			var f = new HarvesterProductivityReference(500);
			long t = 0;
			for (var i = 0; i < 4; i++, t += 500)
				f.Observe(t, 1000, 500, 7, 800);
			for (var i = 0; i < 39; i++, t += 500)
				f.Observe(t, 500, 500, 7, 800);
			Assert.That(f.Fprod, Is.EqualTo(625));
			f.Observe(t, 500, 500, 7, 800);
			f.Observe(t += 500, 500, 500, 7, 800);
			Assert.That(f.Fprod, Is.EqualTo(1000), "after ref_max_age the lower level is the new normal");

			var g = new HarvesterProductivityReference(500);
			t = 0;
			for (var i = 0; i < 4; i++, t += 500)
				g.Observe(t, 1000, 500, 7, 800);
			g.Observe(t, 500, 500, 7, 800);
			g.Observe(t + 500, 500, 500, 7, 800);
			Assert.That(g.Fprod, Is.EqualTo(625));
			g.Observe(t + 1000, 500, 500, 8, 800);
			Assert.That(g.Fprod, Is.EqualTo(1000), "a field-set change re-seeds at once");
		}

		[Test]
		public void RhoIsUnknownWithoutLiveValueAndUnknownChangesNothing()
		{
			Assert.That(HarvesterProductivityReference.Rho(700, 0, 500), Is.EqualTo(-1));
			var f = new HarvesterProductivityReference(500);
			Assert.That(f.Observe(0, -1, 500, 1, 800), Is.EqualTo(1000));
		}

		[Test]
		public void ShortenTripFiresOnlyAfterThreeWindowsAndClearsAfterTwo()
		{
			var h = new WindowHysteresis(HarvesterDemand.ShortenWindows, HarvesterDemand.ClearWindows);
			bool? Long() => HarvesterDemand.CycleTooLong(2000, 1000, 1500);
			bool? Short() => HarvesterDemand.CycleTooLong(1000, 1000, 1500);
			Assert.That(HarvesterDemand.CycleTooLong(0, 1000, 1500), Is.Null);
			Assert.That(h.Observe(Long()), Is.False);
			Assert.That(h.Observe(Long()), Is.False);
			Assert.That(h.Observe(null), Is.False, "unknown changes nothing");
			Assert.That(h.Observe(Long()), Is.True);
			Assert.That(h.Observe(Short()), Is.True);
			Assert.That(h.Observe(Short()), Is.False);
		}

		[Test]
		public void OneRequestCarriesTheReasonsAndOnlyShortenOrDockLiftTheZoneCap()
		{
			Assert.That(HarvesterDemand.Reasons(false, false, true, 0), Is.EqualTo(RefineryReason.None), "no gain, no request");
			var both = HarvesterDemand.Reasons(true, true, true, 5);
			Assert.That(both, Is.EqualTo(RefineryReason.DockGain | RefineryReason.ShortenTrip | RefineryReason.Pressure));
			Assert.That(HarvesterDemand.ZoneCapLift(both), Is.EqualTo(1));
			Assert.That(HarvesterDemand.ZoneCapLift(RefineryReason.Pressure), Is.EqualTo(0));
			Assert.That(HarvesterDemand.ZoneCapLift(RefineryReason.ShortenTrip), Is.EqualTo(1));
		}

		[Test]
		public void LateExpiredDeliveryCannotEvictCurrentRingSlot()
		{
			var ledger = new HarvestIncomeLedger(10);
			ledger.AddDelivery(120, 100, 10, 10);
			ledger.AddDelivery(0, 999, 10, 10);
			Assert.That(ledger.Horizon(120).Delivered, Is.EqualTo(100));
		}

		[Test]
		public void OutOfOrderSampleDoesNotReplaceCurrentCensus()
		{
			var ledger = new HarvestIncomeLedger(10);
			ledger.Sample(100, 2, 1);
			ledger.Sample(90, 99, 99);
			ledger.Sample(110, 2, 1);
			var h = ledger.Horizon(110);
			Assert.That(h.HarvesterTicks, Is.EqualTo(20));
			Assert.That(h.QueueTicks, Is.EqualTo(10));
		}

		[Test]
		public void DelayedSampleCannotEvictCurrentRingSlot()
		{
			var ledger = new HarvestIncomeLedger(10);
			ledger.Sample(0, 1, 0);
			ledger.AddDelivery(120, 100, 10, 10);
			ledger.Sample(10, 1, 0);
			Assert.That(ledger.Horizon(120).Delivered, Is.EqualTo(100));
		}

	}
}
