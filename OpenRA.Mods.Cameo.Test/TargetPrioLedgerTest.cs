#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TARGET-PRIO TP-2 S2 step A2: the shot ledger (TARGET_PRIO_06 section 5 with TARGET_PRIO_07 F3/F4). Test numbers are the design's.
	[TestFixture]
	public sealed class TargetPrioLedgerTest
	{
		const int Interval = 100;
		const uint A = 9;
		const uint B = 10;

		// Baseline sight of a target at the given health (first sight = no drop).
		static void See(TargetPrioLedger ledger, uint target, long health, int now, int type = 0)
		{
			ledger.Reconcile(target, type, health, now, Interval);
		}

		[Test]
		public void InFlightShotsLowerTheNeedAndAreConsumedOnce() // 42
		{
			var l = new TargetPrioLedger();
			See(l, A, 500, 100);

			// 300 fired at tick 100, flight 20: impact 120 > now 100 -> entry.
			ClassicAssert.IsTrue(l.RecordShot(1, A, 300, 100, 20, 100));
			ClassicAssert.AreEqual(300, l.InFlight(A));
			ClassicAssert.AreEqual(200, 500 - l.InFlight(A)); // need 200

			// At 120 the shown health is 200 (drop 300): the entry (impact 120 <= 120) is consumed whole.
			See(l, A, 200, 120);
			ClassicAssert.AreEqual(0, l.InFlight(A));
			ClassicAssert.AreEqual(200, 200 - l.InFlight(A)); // need 200, not 200 - 300
			ClassicAssert.AreEqual(1, l.EntriesConsumed);
		}

		[Test]
		public void ReloadingBeforeAndAfterIsNoShot() // 43
		{
			// sample FireDelay 50, 10 ticks later: counted down to 40. Now 40: no shot (40 > 40 false), same burst.
			ClassicAssert.IsFalse(TargetPrioLedger.ShotSince(50, 3, false, 10, 40, 3, false));
			ClassicAssert.IsFalse(TargetPrioLedger.ShotSince(0, 3, false, 10, 0, 3, false));
			ClassicAssert.IsTrue(TargetPrioLedger.ShotSince(50, 3, false, 10, 55, 3, false)); // reload restarted higher
			ClassicAssert.IsTrue(TargetPrioLedger.ShotSince(50, 3, false, 10, 40, 2, false)); // burst fell
		}

		[Test]
		public void ADisabledArmamentIsNeverAShot()
		{
			// Fable F2 (ffa367a1): a disabled armament does not count its FireDelay down, so 50 -> 50 after 10 ticks would read as a shot.
			ClassicAssert.IsTrue(TargetPrioLedger.ShotSince(50, 3, false, 10, 50, 3, false), "enabled: 50 > 40 is a shot");
			ClassicAssert.IsFalse(TargetPrioLedger.ShotSince(50, 3, true, 10, 50, 3, true), "disabled at both samples: paused, no shot");
			ClassicAssert.IsFalse(TargetPrioLedger.ShotSince(50, 3, false, 10, 50, 3, true), "disabled now");
			ClassicAssert.IsFalse(TargetPrioLedger.ShotSince(50, 3, true, 10, 50, 2, false), "disabled at the last sample, even with a burst change");
		}

		[Test]
		public void ASecondReconcileInTheSameTickCountsNoSecondMiss()
		{
			// Fable F1: two squads reconcile the same target in one tick; one missed volley must not set the hold.
			var l = new TargetPrioLedger(150);
			See(l, A, 500, 100);
			l.RecordShot(1, A, 100, 100, 10, 100); // impact 110
			See(l, A, 500, 110); // squad 1: due 100, no drop: miss 1
			See(l, A, 500, 110); // squad 2, same tick: ignored
			ClassicAssert.IsFalse(l.IsHeld(A, 110));
			See(l, A, 500, 120); // next tick: miss 2 -> hold
			ClassicAssert.IsTrue(l.IsHeld(A, 120));
		}

		[Test]
		public void AnImpactEstimatedEarlyStillTeachesWhenTheDropArrives()
		{
			// Fable N1: the entry is due at 10 with no drop yet; the drop shows at 20. The per-entry flag keeps it for that sample.
			var l = new TargetPrioLedger();
			See(l, A, 1000, 0);
			l.RecordShot(1, A, 200, 0, 10, 0); // impact 10
			See(l, A, 1000, 10); // due, no drop: no sample, the entry stays unsampled
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(A));
			See(l, A, 900, 20); // drop 100, unsampled 200 due: sample 2000; c = (3000 + 2000) / 4 = 1250
			ClassicAssert.AreEqual(1250, l.CorrectionPermille(A));
		}

		[Test]
		public void ReservationOfAnotherSquadIsSubtractedAndExpires() // 44
		{
			var l = new TargetPrioLedger();
			l.Reserve(1, 1, A, 200, 150);

			ClassicAssert.AreEqual(200, l.Reserved(A, 2, 100, 50)); // squad 2 sees squad 1's 200
			ClassicAssert.AreEqual(0, l.Reserved(A, 1, 100, 50)); // never its own
			ClassicAssert.AreEqual(200, l.Reserved(A, 2, 199, 50)); // expected 150 + interval 50 = 200: live at 199
			ClassicAssert.AreEqual(0, l.Reserved(A, 2, 200, 50)); // no shot by 200: ended
		}

		[Test]
		public void ForgettingATargetClearsEntriesReservationsAndCorrection() // 45
		{
			var l = new TargetPrioLedger();
			See(l, A, 800, 0, 7);
			l.RecordShot(1, A, 400, 0, 10, 0);
			l.Reserve(1, 2, A, 100, 50);
			See(l, A, 600, 10, 7); // due 400, drop 200: sample 2000, c = (3000 + 2000) / 4 = 1250
			ClassicAssert.AreEqual(1250, l.CorrectionPermille(A));

			l.ForgetTarget(A);

			ClassicAssert.AreEqual(0, l.InFlight(A));
			ClassicAssert.AreEqual(0, l.Reserved(A, 99, 10, Interval));
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(A));
			ClassicAssert.AreEqual(0, l.EntryCount);
			ClassicAssert.AreEqual(0, l.ReservationCount);
		}

		[Test]
		public void ForgettingAShooterKeepsItsShotsInFlight()
		{
			var l = new TargetPrioLedger();
			l.RecordShot(1, A, 300, 100, 20, 100);
			l.Reserve(1, 1, B, 100, 150);
			l.Reserve(1, 2, B, 50, 150);

			l.ForgetShooter(1);

			ClassicAssert.AreEqual(300, l.InFlight(A));
			ClassicAssert.AreEqual(50, l.Reserved(B, 99, 100, Interval)); // only shooter 2's reservation is left
		}

		[Test]
		public void TwoReconcilesWithDamageDueAndNoDropHoldTheTarget() // 48
		{
			var l = new TargetPrioLedger(150);
			See(l, A, 500, 100);
			See(l, B, 500, 100);
			l.RecordShot(1, A, 100, 100, 10, 100); // impact 110

			See(l, A, 500, 110); // due 100, no drop: one miss
			ClassicAssert.IsFalse(l.IsHeld(A, 110));
			See(l, A, 500, 120); // 110 + 100 > 120: still live and due, no drop: second miss -> hold until 120 + 150 = 270
			ClassicAssert.IsTrue(l.IsHeld(A, 120));
			ClassicAssert.IsTrue(l.IsHeld(A, 269));
			ClassicAssert.IsFalse(l.IsHeld(A, 270));
			ClassicAssert.IsFalse(l.IsHeld(B, 120)); // other targets are unaffected
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(A)); // a miss teaches nothing
		}

		[Test]
		public void ShotThatAlreadyLandedGetsNoEntry() // 62
		{
			var l = new TargetPrioLedger();
			ClassicAssert.IsFalse(l.RecordShot(1, A, 300, 100, 0, 100)); // instant: impact 100 is not after 100
			ClassicAssert.IsFalse(l.RecordShot(1, A, 300, 90, 5, 100)); // landed at 95
			ClassicAssert.AreEqual(0, l.InFlight(A));
			ClassicAssert.AreEqual(0, l.EntryCount);
		}

		[Test]
		public void MidBurstShotUsesTheBurstDelayNotTheReload() // 63
		{
			ClassicAssert.AreEqual(80, TargetPrioLedger.DelayAfterShot(3, 3, 80, 5)); // volley ended: full reload
			ClassicAssert.AreEqual(5, TargetPrioLedger.DelayAfterShot(2, 3, 80, 5)); // mid-burst: burst delay
		}

		[Test]
		public void WrongDelayStaysInsideTheLastInterval() // 64
		{
			// now 1000, FireDelay_now 70, last sample at 950. Right D = 100: 1000 - 30 = 970.
			ClassicAssert.AreEqual(970, TargetPrioLedger.FireTick(1000, 100, 70, 950));
			// D too high by 50: 1000 - 80 = 920 -> clamped to sample + 1 = 951.
			ClassicAssert.AreEqual(951, TargetPrioLedger.FireTick(1000, 150, 70, 950));
			// D too low by 50: 1000 - (-20) = 1020 -> clamped to now = 1000.
			ClassicAssert.AreEqual(1000, TargetPrioLedger.FireTick(1000, 50, 70, 950));
		}

		[Test]
		public void DropNeverConsumesAnEntryStillInFlight() // 65
		{
			var l = new TargetPrioLedger();
			See(l, A, 1000, 100);
			l.RecordShot(1, A, 300, 100, 50, 100); // impact 150

			See(l, A, 800, 120); // drop 200 at 120: nothing due (150 > 120), entry stays
			ClassicAssert.AreEqual(300, l.InFlight(A));
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(A)); // nothing of ours came due: no teaching
		}

		[Test]
		public void ReplanMovingAShooterLeavesNothingOnTheOldTarget() // 66
		{
			var l = new TargetPrioLedger();
			l.ReplaceSquad(1);
			l.Reserve(1, 5, A, 100, 150);
			l.ReplaceSquad(1); // the next plan replaces the whole set
			l.Reserve(1, 5, B, 100, 150);

			ClassicAssert.AreEqual(0, l.Reserved(A, 2, 100, Interval));
			ClassicAssert.AreEqual(100, l.Reserved(B, 2, 100, Interval));
			ClassicAssert.AreEqual(1, l.ReservationCount);
		}

		[Test]
		public void RetreatEndsAllReservationsOfTheSquad() // 67
		{
			var l = new TargetPrioLedger();
			l.Reserve(1, 5, A, 100, 150);
			l.Reserve(1, 6, B, 100, 150);
			l.Reserve(2, 7, A, 40, 150);

			l.EndSquad(1);

			ClassicAssert.AreEqual(40, l.Reserved(A, 99, 100, Interval)); // squad 2 untouched
			ClassicAssert.AreEqual(0, l.Reserved(B, 99, 100, Interval));
		}

		[Test]
		public void ShotAtAnotherTargetThanOrderedWritesNoEntryAndEndsTheReservation() // 68
		{
			var l = new TargetPrioLedger();
			l.Reserve(1, 5, A, 100, 150);

			// The caller passes 0: its last order to shooter 5 is not the current one (auto-target shot).
			ClassicAssert.IsFalse(l.RecordShot(5, 0, 100, 100, 20, 100));

			ClassicAssert.AreEqual(0, l.Reserved(A, 2, 100, Interval));
			ClassicAssert.AreEqual(0, l.InFlight(A));
			ClassicAssert.AreEqual(0, l.EntryCount);
		}

		[Test]
		public void CorrectionStaysInsideItsClamp()
		{
			// Upper: each cycle one shot of 100000 due, drop 1: sample clamps to 4000. c: 1000, 1750, 2312, 2734, 3050, 3287, 3465,
			// 3598, 3698, 3773, 3829, 3871, 3903 ... never above 4000 (integer EMA).
			var l = new TargetPrioLedger();
			var health = 1000000L;
			var now = 0;
			See(l, A, health, now);
			for (var i = 0; i < 20; i++)
			{
				l.RecordShot(1, A, 100000, now, 10, now);
				now += 10;
				health -= 1;
				See(l, A, health, now);
				now += 200; // the leftover entry is older than impact + interval at the next visit
			}

			ClassicAssert.LessOrEqual(l.CorrectionPermille(A), 4000);
			ClassicAssert.Greater(l.CorrectionPermille(A), 3900);

			// Lower: due 1, drop 1000: sample clamps to 800. c: 1000, 950, 912, 884, 863, 847, 835 ... never below 800.
			var m = new TargetPrioLedger();
			health = 1000000L;
			now = 0;
			See(m, B, health, now);
			for (var i = 0; i < 12; i++)
			{
				m.RecordShot(1, B, 1, now, 10, now);
				now += 10;
				health -= 1000;
				See(m, B, health, now);
				now += 200;
			}

			ClassicAssert.GreaterOrEqual(m.CorrectionPermille(B), 800);
			ClassicAssert.LessOrEqual(m.CorrectionPermille(B), 850);
		}

		[Test]
		public void DropWithNoOwnEntryDueTeachesNothing()
		{
			var l = new TargetPrioLedger();
			See(l, A, 500, 100, 7);
			See(l, A, 400, 110, 7); // someone else's damage: no entry at all
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(A));

			l.RecordShot(1, A, 100, 110, 50, 110); // impact 160, still in flight
			See(l, A, 300, 120, 7); // a drop, but ours has not come due
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(A));
			See(l, B, 100, 120, 7);
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(B)); // the type mean is untouched too
		}

		[Test]
		public void APartlyConsumedEntryTeachesOnlyOnce()
		{
			// Workhorse review fix: a c(j) sample counts entries that came due since the last reconcile, at full damage.
			var l = new TargetPrioLedger();
			See(l, A, 1000, 0);
			l.RecordShot(1, A, 400, 0, 10, 0); // impact 10
			See(l, A, 900, 10); // newly due 400, drop 100: sample 4000; c = (3000 + 4000) / 4 = 1750; 300 of the entry stays
			ClassicAssert.AreEqual(1750, l.CorrectionPermille(A));
			ClassicAssert.AreEqual(300, l.InFlight(A));

			See(l, A, 800, 20); // the leftover was sampled at 10: no new sample (a re-count would give (5250 + 3000) / 4 = 2062)
			ClassicAssert.AreEqual(1750, l.CorrectionPermille(A));
			ClassicAssert.AreEqual(200, l.InFlight(A), "the drop still consumes the leftover");
		}

		[Test]
		public void NewContactStartsAtTheRunningMeanOfItsType()
		{
			var l = new TargetPrioLedger();
			See(l, A, 800, 0, 7);
			l.RecordShot(1, A, 400, 0, 10, 0);
			See(l, A, 600, 10, 7); // due 400, drop 200: sample 2000; c(A) = (3000 + 2000) / 4 = 1250; mean(7) = (3 * 1000 + 2000) / 4 = 1250

			See(l, B, 500, 20, 7);
			ClassicAssert.AreEqual(1250, l.CorrectionPermille(B)); // same type: starts at 1250

			See(l, 11, 500, 20, 8);
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(11)); // other type: neutral
		}

		[Test]
		public void ConsumptionTakesOnlyDueEntriesOldestImpactFirstAndPartially()
		{
			var l = new TargetPrioLedger();
			See(l, A, 1000, 100);
			l.RecordShot(1, A, 100, 100, 50, 100); // seq 0, impact 150
			l.RecordShot(2, A, 70, 100, 10, 100); // seq 1, impact 110 (older impact, inserted later)

			See(l, A, 800, 130); // drop 200: only seq 1 (impact 110) is due; consumed 70; seq 0 (150) untouched
			ClassicAssert.AreEqual(100, l.InFlight(A));
			ClassicAssert.AreEqual(1, l.EntryCount);

			See(l, A, 750, 160); // drop 50: seq 0 due (150 <= 160): partial, 100 - 50 = 50 left
			ClassicAssert.AreEqual(50, l.InFlight(A));
		}

		[Test]
		public void EntryIsDroppedAtImpactPlusInterval()
		{
			var l = new TargetPrioLedger();
			See(l, A, 500, 100);
			l.RecordShot(1, A, 100, 100, 10, 100); // impact 110, expires at 210

			See(l, A, 500, 209);
			ClassicAssert.AreEqual(100, l.InFlight(A)); // 209 < 210 (this visit also counts as a miss, see the hold test)
			See(l, A, 500, 210);
			ClassicAssert.AreEqual(0, l.InFlight(A));
			ClassicAssert.AreEqual(1, l.EntriesExpired);
		}

		[Test]
		public void ReservationIsNeverAnEntry()
		{
			var l = new TargetPrioLedger();
			See(l, A, 500, 100);
			l.Reserve(1, 5, A, 300, 120);

			ClassicAssert.AreEqual(0, l.InFlight(A));
			ClassicAssert.AreEqual(0, l.EntryCount);
			See(l, A, 200, 130); // a drop with only a reservation: nothing due, nothing consumed, no teaching
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(A));
			ClassicAssert.AreEqual(1, l.ReservationCount);
			ClassicAssert.AreEqual(0, l.EntriesConsumed);
		}

		[Test]
		public void ForgetStaleDropsTargetsNotReconciledForMaxAge()
		{
			// Fable N3 (ffa367a1): the wiring forgets unseen or dead targets once per tick.
			var l = new TargetPrioLedger();
			See(l, A, 800, 0, 7);
			l.RecordShot(1, A, 400, 0, 10, 0);
			See(l, A, 600, 10, 7); // c(A) = 1250
			See(l, B, 500, 200);
			l.Reserve(1, 2, A, 100, 50);

			ClassicAssert.AreEqual(0, l.ForgetStale(310, 300), "A was reconciled at 10: 300 ticks ago, not more");
			ClassicAssert.AreEqual(1, l.ForgetStale(311, 300), "A: 301 > 300");
			ClassicAssert.AreEqual(1000, l.CorrectionPermille(A), "contact lost resets c(j)");
			ClassicAssert.AreEqual(0, l.ReservationCount);
			ClassicAssert.AreEqual(0, l.ForgetStale(311, 300), "B (reconciled at 200) stays");
		}

		static string Source(string file) => System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheWiringIsOffInCodeAndOnlyCountsOrderedShots()
		{
			ClassicAssert.AreEqual("tp_ledger", AblationIds.TargetPrioShotLedger);
			StringAssert.Contains("public readonly bool TargetPrioShotLedger = false;", Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.TargetPrio.cs"));
			StringAssert.DoesNotContain("TargetPrioShotLedger", Source("packaging/ai.yaml"), "not armed in any bot block");

			var w = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TargetPrioLedger.cs");
			StringAssert.Contains("internal bool TpLedgerOn => Info.TargetPrioShotLedger && TpAllocOn && !ablateTpLedger.Off(Player, AblationIds.TargetPrioShotLedger);", w);
			StringAssert.Contains("var disabled = arm.IsTraitDisabled;", w);
			StringAssert.Contains("if (f.RequestedTarget.Type == TargetType.Actor && f.RequestedTarget.Actor == target)", w, "F4c: the order must still be current");
			StringAssert.Contains("tpLedger.RecordShot(shooter.ActorID, 0, 0, now, 0, now);", w, "a shot not on the ordered target ends the reservation, no entry");
			StringAssert.Contains("return Math.Max(0, health - tpLedger.InFlight(target.ActorID) - tpLedger.Reserved(target.ActorID, st.Seq, now, interval));", w);
			StringAssert.Contains("tpLedger.ForgetStale(now, TpLedgerForgetTicks);", w);

			var m = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TargetPrio.cs");
			StringAssert.Contains("if (ledger)\n\t\t\t\t\t\talloc.Need[j] = TpLedgerNeed(st, t, alloc.Need[j], now, interval);", m);
			StringAssert.Contains("tpLedger.ReplaceSquad(st.Seq);", m);
			StringAssert.Contains("if (st.Seq != 0 && TpLedgerOn)\n\t\t\t\ttpLedger.EndSquad(st.Seq);", m);
		}

		static List<long> Script()
		{
			var l = new TargetPrioLedger(150);
			var o = new List<long>();
			See(l, A, 900, 0, 3);
			See(l, B, 600, 0, 3);
			l.RecordShot(1, A, 300, 0, 20, 0);
			l.RecordShot(2, A, 200, 5, 30, 5);
			l.Reserve(1, 3, B, 250, 40);
			l.Reserve(2, 4, B, 100, 40);
			See(l, A, 700, 25, 3);
			o.Add(l.InFlight(A));
			See(l, A, 700, 40, 3);
			See(l, A, 700, 50, 3);
			o.Add(l.InFlight(A));
			o.Add(l.CorrectionPermille(A));
			o.Add(l.IsHeld(A, 60) ? 1 : 0);
			o.Add(l.Reserved(B, 1, 30, 50));
			l.RecordShot(3, B, 90, 30, 10, 30);
			o.Add(l.Reserved(B, 9, 30, 50));
			See(l, B, 510, 45, 3);
			o.Add(l.InFlight(B));
			o.Add(l.CorrectionPermille(B));
			return o;
		}

		[Test]
		public void SameCallsTwiceGiveTheSameResults()
		{
			CollectionAssert.AreEqual(Script(), Script());
		}
	}
}
