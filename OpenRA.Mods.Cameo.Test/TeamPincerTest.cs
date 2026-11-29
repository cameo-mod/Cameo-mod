#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TEAM-CLUSTER-01 slice team_pincer, the pure core: the pinned cases of design note 03 section D and of note 05 section D.
	[TestFixture]
	public class TeamPincerTest
	{
		const int X = TeamPincer.Unreachable;

		// ---- note 03 D1

		[Test]
		public void ProngsAreEntrancesOrWhatTheValueCanFill()
		{
			Assert.That(TeamPincer.ProngCount(3, 9000, 4000, 1000), Is.EqualTo(2), "note 03 pin: 3 entrances, 9000 committed, 4000 per prong");
			Assert.That(TeamPincer.ProngCount(2, 20000, 4000, 1000), Is.EqualTo(2), "never more than the entrances");
			Assert.That(TeamPincer.ProngCount(3, 3000, 4000, 1000), Is.EqualTo(1), "too small to split");
			Assert.That(TeamPincer.ProngCount(1, 90000, 4000, 1000), Is.EqualTo(1), "one entrance: one route");
			Assert.That(TeamPincer.ProngCount(4, 8000, 4000, 1500), Is.EqualTo(3), "the bias shifts the count");
			Assert.That(TeamPincer.ProngCount(4, 8000, 0, 1000), Is.EqualTo(1));
			Assert.That(TeamPincer.RaidValue(10000, 150), Is.EqualTo(1500));
		}

		// ---- note 03 D2

		static int[][] GateEta(params int[][] rows) => rows;

		[Test]
		public void ASeatOpensASecondGateInsideTheSlack()
		{
			// Both seats are nearest to gate 0. B reaches gate 1 within 25% of its own way, A does not.
			var seats = new (string, long, int[])[] { ("a", 4500, [100, 300, 900]), ("b", 4500, [110, 120, 900]) };
			var gates = GateEta([0, 100, 200], [100, 0, 100], [200, 100, 0]);
			Assert.That(TeamPincer.AssignGates(seats, 3, 2, 250, 4000, gates), Is.EqualTo(new[] { 0, 1 }));

			// The same seats in the other order: the same gates.
			var swapped = new (string, long, int[])[] { seats[1], seats[0] };
			Assert.That(TeamPincer.AssignGates(swapped, 3, 2, 250, 4000, gates), Is.EqualTo(new[] { 1, 0 }));

			// No slack: nobody moves, one route.
			Assert.That(TeamPincer.AssignGates(seats, 3, 2, 0, 4000, gates), Is.EqualTo(new[] { 0, 0 }));
		}

		[Test]
		public void ASmallProngMergesIntoItsNearestNeighbour()
		{
			// note 03 pin: a prong of 1500 merges. Gate 1 is nearer to gate 2 than to gate 0.
			var seats = new (string, long, int[])[] { ("a", 5000, [100, 500, 900]), ("b", 1500, [500, 100, 500]), ("c", 5000, [900, 500, 100]) };
			var gates = GateEta([0, 200, 300], [200, 0, 100], [300, 100, 0]);
			Assert.That(TeamPincer.AssignGates(seats, 3, 3, 250, 4000, gates), Is.EqualTo(new[] { 0, 2, 2 }));
		}

		[Test]
		public void OneProngTooManyMergesTheSmallestAndAnUnreachableGateIsNeverTaken()
		{
			var seats = new (string, long, int[])[] { ("a", 5000, [100, X, 900]), ("b", 6000, [X, 100, 500]), ("c", 7000, [900, 500, 100]) };
			var gates = GateEta([0, 200, 300], [200, 0, 100], [300, 100, 0]);
			Assert.That(TeamPincer.AssignGates(seats, 3, 2, 250, 4000, gates), Is.EqualTo(new[] { 2, 1, 2 }),
				"a (the smallest) merges; gate 1 is nearer to its gate but a cannot reach it, so it joins gate 2");

			// A prong that can reach no other gate in use stays, although it is one too many.
			var stuck = new (string, long, int[])[] { ("a", 5000, [100, X, X]), ("b", 6000, [X, 100, X]), ("c", 7000, [X, X, 100]) };
			Assert.That(TeamPincer.AssignGates(stuck, 3, 2, 250, 4000, gates), Is.EqualTo(new[] { 0, 1, 2 }));

			var island = new (string, long, int[])[] { ("a", 5000, [X, X, X]), ("b", 6000, [100, X, X]) };
			Assert.That(TeamPincer.AssignGates(island, 3, 2, 250, 4000, gates), Is.EqualTo(new[] { -1, 0 }));
		}

		// ---- note 03 D3

		[Test]
		public void AProngWithoutAHiddenStageMergesOrGathersAtHome()
		{
			int[][] via = [[100, 110, 400], [300, 100, 300], [400, 500, 100]];

			// Prong 0 has no hidden point: prong 1's gate is within the slack, so it merges there.
			var some = TeamPincer.StageFallback([false, true, true], via, 250);
			Assert.That(some[0], Is.EqualTo((TeamPincer.StageKind.Merge, 1)));
			Assert.That(some[1], Is.EqualTo((TeamPincer.StageKind.Own, 1)));

			// Prong 2 has none and no gate within the slack: it gathers in its base zone.
			var home = TeamPincer.StageFallback([true, true, false], via, 250);
			Assert.That(home[2], Is.EqualTo((TeamPincer.StageKind.Home, -1)));

			// Nobody has one: one route, no pincer.
			var none = TeamPincer.StageFallback([false, false, false], via, 250);
			Assert.That(none[0].Kind, Is.EqualTo(TeamPincer.StageKind.OneRoute));
			Assert.That(none[2].Kind, Is.EqualTo(TeamPincer.StageKind.OneRoute));
		}

		// ---- note 03 D4

		[Test]
		public void TheProngsLeaveSoThatTheyStageTogether()
		{
			var (stage, depart) = TeamPincer.Stagger(1000, [300, 500, 400], 250);
			Assert.That(stage, Is.EqualTo(1625), "the longest travel plus a quarter");
			Assert.That(depart, Is.EqualTo(new[] { 1325, 1125, 1225 }));
			Assert.That(depart[0] + 300 == stage && depart[1] + 500 == stage && depart[2] + 400 == stage, Is.True);
		}

		// ---- note 03 D5

		static readonly long[] Awarded = [4000, 4000, 2000];
		static readonly int[] Near = [1000, 1000, 1000];
		static readonly TeamPincer.Bars Bars = new(6000, 7000, 15);

		static TeamPincer.StagedReport[] Reports(int tick, params (long Value, int Units)[] staged)
		{
			var reports = new TeamPincer.StagedReport[staged.Length];
			for (var i = 0; i < staged.Length; i++)
				reports[i] = new TeamPincer.StagedReport(3, 7, tick, staged[i].Value, staged[i].Units);

			return reports;
		}

		[Test]
		public void EveryProngStagedMeansGo()
		{
			var call = TeamPincer.Decide(1700, 1625, 1500, Reports(1690, (3300, 8), (4000, 10), (1600, 4)), Awarded, Near, 800, 3, 7, 75, Bars, out var goes);
			Assert.That(call, Is.EqualTo(TeamPincer.GoCall.Go));
			Assert.That(goes, Is.EqualTo(new[] { true, true, true }));
		}

		// Sol FIX on ca14bd4f: every prong at its staged share is not a go by itself; the bars are checked on the live values, before and at the deadline.
		[Test]
		public void EveryProngStagedButTheBarsFailIsNoGo()
		{
			// Each prong holds 80% of its award: 3200 + 3200 + 1600 = 8000 raw, but only 12 units against a unit bar of 15.
			var staged = Reports(3120, (3200, 5), (3200, 5), (1600, 2));
			var call = TeamPincer.Decide(3125, 1625, 1500, staged, Awarded, Near, 800, 3, 7, 75, Bars, out var goes);
			Assert.That(call, Is.EqualTo(TeamPincer.GoCall.Withdraw), "at the deadline");
			Assert.That(goes, Is.EqualTo(new[] { false, false, false }));

			var early = Reports(1690, (3200, 5), (3200, 5), (1600, 2));
			Assert.That(TeamPincer.Decide(1700, 1625, 1500, early, Awarded, Near, 800, 3, 7, 75, Bars, out _), Is.EqualTo(TeamPincer.GoCall.Wait), "before it: wait");

			// The same shares with the need not met in effective value (far prongs): no go either.
			var far = Reports(3120, (3300, 8), (4000, 10), (1600, 4));
			Assert.That(TeamPincer.Decide(3125, 1625, 1500, far, Awarded, [600, 600, 600], 800, 3, 7, 75, Bars, out _), Is.EqualTo(TeamPincer.GoCall.Withdraw));
		}

		[Test]
		public void BeforeTheTimeoutAMissingProngIsWaitedFor()
		{
			var call = TeamPincer.Decide(1700, 1625, 1500, Reports(1690, (4000, 10), (4000, 10), (400, 1)), Awarded, Near, 800, 3, 7, 75, Bars, out var goes);
			Assert.That(call, Is.EqualTo(TeamPincer.GoCall.Wait));
			Assert.That(goes, Is.EqualTo(new[] { false, false, false }));
		}

		[Test]
		public void AtTheTimeoutTheStagedProngsGoWhenTheBarsHoldAndTheMissingOneIsReleased()
		{
			// note 03 pin: 100% / 100% / 20% staged, the bars met by the first two.
			var call = TeamPincer.Decide(3125, 1625, 1500, Reports(3120, (4000, 10), (4000, 10), (400, 1)), Awarded, Near, 800, 3, 7, 75, Bars, out var goes);
			Assert.That(call, Is.EqualTo(TeamPincer.GoCall.Go));
			Assert.That(goes, Is.EqualTo(new[] { true, true, false }));
		}

		[Test]
		public void AStaleReportCountsAsNothing()
		{
			// note 03 pin: the same, but prong 1's report is 80 ticks old: it counts 0 and the bars fail.
			var reports = Reports(3120, (4000, 10), (4000, 10), (400, 1));
			reports[1] = new TeamPincer.StagedReport(3, 7, 3045, 4000, 10);
			var call = TeamPincer.Decide(3125, 1625, 1500, reports, Awarded, Near, 800, 3, 7, 75, Bars, out var goes);
			Assert.That(call, Is.EqualTo(TeamPincer.GoCall.Withdraw));
			Assert.That(goes, Is.EqualTo(new[] { false, false, false }));

			// A report of an older order or leader generation is nothing either.
			reports[1] = new TeamPincer.StagedReport(3, 6, 3120, 4000, 10);
			Assert.That(TeamPincer.Decide(3125, 1625, 1500, reports, Awarded, Near, 800, 3, 7, 75, Bars, out _), Is.EqualTo(TeamPincer.GoCall.Withdraw));
			reports[1] = new TeamPincer.StagedReport(2, 7, 3120, 4000, 10);
			Assert.That(TeamPincer.Decide(3125, 1625, 1500, reports, Awarded, Near, 800, 3, 7, 75, Bars, out _), Is.EqualTo(TeamPincer.GoCall.Withdraw));
		}

		[Test]
		public void TheBarsAreCheckedOnWhatIsStagedNotOnWhatWasAwarded()
		{
			// Enough raw value but the units are short: withdraw. Far prongs count less against the need.
			var short1 = Reports(3120, (4000, 5), (4000, 5), (0, 0));
			Assert.That(TeamPincer.Decide(3125, 1625, 1500, short1, Awarded, Near, 800, 3, 7, 75, Bars, out _), Is.EqualTo(TeamPincer.GoCall.Withdraw));

			var far = Reports(3120, (4000, 10), (4000, 10), (0, 0));
			Assert.That(TeamPincer.Decide(3125, 1625, 1500, far, Awarded, [600, 600, 600], 800, 3, 7, 75, Bars, out _), Is.EqualTo(TeamPincer.GoCall.Withdraw),
				"effective 4800 against a need of 6000");

			// Attacked while staging: the same test on live values decides between waiting and withdrawing.
			Assert.That(TeamPincer.HoldsBars([4000, 3500, 0], [10, 9, 0], Near, [true, true, false], Bars), Is.True);
			Assert.That(TeamPincer.HoldsBars([4000, 2500, 0], [10, 6, 0], Near, [true, true, false], Bars), Is.False);
		}

		// ---- note 03 D7

		[Test]
		public void RetriesBackOffAndEndAfterThree()
		{
			Assert.That(TeamPincer.NextTryTick(1000, 1, 1500), Is.EqualTo(2500));
			Assert.That(TeamPincer.NextTryTick(1000, 2, 1500), Is.EqualTo(4000));
			Assert.That(TeamPincer.NextTryTick(1000, 3, 1500), Is.EqualTo(7000));
			Assert.That(TeamPincer.NextTryTick(1000, 0, 1500), Is.EqualTo(int.MinValue), "no failure yet: at once");
			Assert.That(TeamPincer.StagingAllowed(2), Is.True);
			Assert.That(TeamPincer.StagingAllowed(3), Is.False, "note 03 pin: after the third failure the fourth try has no staging");
		}

		// ---- note 05 D (air support), cases 1-14. Defaults: ETA_hold 300, ETA_strike 100, ratio 1000, T_contact 1000, go 200, timeout 750.

		[Test]
		public void AirDepartsOnThePredictionAndHoldsFromItsArrival()
		{
			var depart = TeamPincerAir.DepartTick(200, 1000, 1000, 300, 100);
			Assert.That(TeamPincerAir.Lead(1000, 300, 100), Is.EqualTo(400));
			Assert.That(depart, Is.EqualTo(600), "case 1");
			Assert.That(depart + 300, Is.EqualTo(900), "case 1: holding starts");

			Assert.That(TeamPincerAir.DepartTick(200, 1000, 1500, 300, 100), Is.EqualTo(400), "case 4");
			Assert.That(TeamPincerAir.DepartTick(200, 1000, 2000, 450, 150), Is.EqualTo(200), "case 5: never before the go");
			Assert.That(TeamPincerAir.Lead(9000, 300, 100), Is.EqualTo(800), "the ratio is clamped to 500..2000");
			Assert.That(TeamPincerAir.Lead(1, 300, 100), Is.EqualTo(200));
		}

		[Test]
		public void TheStrikeNeedsObservedContactAndStartsAtTheHoldPoint()
		{
			Assert.That(TeamPincerAir.StrikeStart(950, 900) + 100, Is.EqualTo(1050), "case 2");
			Assert.That(TeamPincerAir.StrikeStart(1100, 900) + 100, Is.EqualTo(1200), "case 3");
			Assert.That(TeamPincerAir.StrikeStart(850, 900) + 100, Is.EqualTo(1000), "case 6: contact before the hold point is reached");
			Assert.That(TeamPincerAir.DirectDepart(980, 0) + 380, Is.EqualTo(1360), "case 8");
			Assert.That(TeamPincerAir.DirectDepart(980, 1040), Is.EqualTo(1040), "Sol: contact during the return leg waits for home");
			Assert.That(TeamPincerAir.ContactCounts(3, 6, 3, 7), Is.False, "case 14");
			Assert.That(TeamPincerAir.ContactCounts(3, 7, 3, 7), Is.True);

			// The deadline is predicted contact + timeout = 1750: contact at it counts, after it does not, none (-1) never.
			Assert.That(TeamPincerAir.ContactOnTime(1750, 1750), Is.True);
			Assert.That(TeamPincerAir.ContactOnTime(1751, 1750), Is.False);
			Assert.That(TeamPincerAir.ContactOnTime(-1, 1750), Is.False);
		}

		static TeamPincerAir.Facts Facts(int now, bool live = true, bool contact = false, bool timedOut = false, bool departDue = false, bool hasHold = true,
			bool holdValid = true, bool repick = false, bool atHold = false, bool atHome = false) =>
			new(now, live, contact, timedOut, departDue, hasHold, holdValid, repick, atHold, atHome);

		[Test]
		public void TheAirStepFollowsNote05()
		{
			// Case 1: home until the departure tick, then to the hold point, holding on arrival.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Home, Facts(599)), Is.EqualTo((TeamPincerAir.AirPhase.Home, TeamPincerAir.AirAction.None)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Home, Facts(600, departDue: true)), Is.EqualTo((TeamPincerAir.AirPhase.ToHold, TeamPincerAir.AirAction.Depart)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.ToHold, Facts(900, atHold: true)), Is.EqualTo((TeamPincerAir.AirPhase.Holding, TeamPincerAir.AirAction.Hold)));

			// Case 3: at 1050 the predicted contact has passed, nothing was observed: still holding. Contact at 1100: strike.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Holding, Facts(1050)), Is.EqualTo((TeamPincerAir.AirPhase.Holding, TeamPincerAir.AirAction.None)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Holding, Facts(1100, contact: true)), Is.EqualTo((TeamPincerAir.AirPhase.Strike, TeamPincerAir.AirAction.StrikeFromHold)));

			// Case 6: contact on the way: the group is authorized but still flies through the hold point; the strike leg starts there, without a stop.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.ToHold, Facts(850, contact: true)), Is.EqualTo((TeamPincerAir.AirPhase.Transit, TeamPincerAir.AirAction.FlyThroughHold)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Transit, Facts(880, contact: true)), Is.EqualTo((TeamPincerAir.AirPhase.Transit, TeamPincerAir.AirAction.None)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Transit, Facts(900, contact: true, atHold: true)), Is.EqualTo((TeamPincerAir.AirPhase.Strike, TeamPincerAir.AirAction.StrikeFromHold)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.ToHold, Facts(900, contact: true, atHold: true)), Is.EqualTo((TeamPincerAir.AirPhase.Strike, TeamPincerAir.AirAction.StrikeFromHold)));

			// The hold point falls under new anti-air during the transit: re-pick and fly through the new one, else home (the stay-home rule, contact kept).
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Transit, Facts(880, contact: true, holdValid: false, repick: true)), Is.EqualTo((TeamPincerAir.AirPhase.Transit, TeamPincerAir.AirAction.Repick)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Transit, Facts(880, contact: true, holdValid: false)), Is.EqualTo((TeamPincerAir.AirPhase.Return, TeamPincerAir.AirAction.GoHome)));

			// Case 7: no contact by the timeout: return, and the group is ended for this order.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Holding, Facts(1750, timedOut: true)), Is.EqualTo((TeamPincerAir.AirPhase.ReturnEnded, TeamPincerAir.AirAction.GoHome)));

			// Sol FIX: the timeout is final. A report that arrives after it (the wiring passes on-time contact only; even if one slipped through) launches nothing.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.ReturnEnded, Facts(1760, contact: true)), Is.EqualTo((TeamPincerAir.AirPhase.ReturnEnded, TeamPincerAir.AirAction.None)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.ReturnEnded, Facts(1900, contact: true, atHome: true)), Is.EqualTo((TeamPincerAir.AirPhase.Ended, TeamPincerAir.AirAction.None)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Ended, Facts(1901, contact: true, hasHold: false)), Is.EqualTo((TeamPincerAir.AirPhase.Ended, TeamPincerAir.AirAction.None)));

			// A holding group whose contact came on time strikes even when the step runs at the deadline; a late one (not on time) returns.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Holding, Facts(1750, contact: true, timedOut: true)), Is.EqualTo((TeamPincerAir.AirPhase.Strike, TeamPincerAir.AirAction.StrikeFromHold)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Holding, Facts(1760, contact: TeamPincerAir.ContactOnTime(1755, 1750), timedOut: true)),
				Is.EqualTo((TeamPincerAir.AirPhase.ReturnEnded, TeamPincerAir.AirAction.GoHome)));

			// Cases 8, 9 and 13: no hold point (or a must-land type): at home until contact, then straight to the target; never without contact.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Home, Facts(900, departDue: true, hasHold: false)), Is.EqualTo((TeamPincerAir.AirPhase.Home, TeamPincerAir.AirAction.None)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Home, Facts(980, contact: true, hasHold: false)), Is.EqualTo((TeamPincerAir.AirPhase.Strike, TeamPincerAir.AirAction.StrikeDirect)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Home, Facts(1750, timedOut: true, departDue: true, hasHold: false)), Is.EqualTo((TeamPincerAir.AirPhase.Ended, TeamPincerAir.AirAction.None)),
				"case 9: never departs; a stay-home group does not launch on a first contact after its timeout");

			// Cases 10 and 11: the hold point falls under new anti-air: re-pick inside the leash, else home and the stay-home rule.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Holding, Facts(800, holdValid: false, repick: true)), Is.EqualTo((TeamPincerAir.AirPhase.ToHold, TeamPincerAir.AirAction.Repick)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.ToHold, Facts(800, holdValid: false)), Is.EqualTo((TeamPincerAir.AirPhase.Return, TeamPincerAir.AirAction.GoHome)));

			// Sol's edge: contact during the return leg does nothing until home; then the direct strike, if the order is still live.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Return, Facts(990, contact: true)), Is.EqualTo((TeamPincerAir.AirPhase.Return, TeamPincerAir.AirAction.None)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Return, Facts(1040, contact: true, atHome: true)), Is.EqualTo((TeamPincerAir.AirPhase.Home, TeamPincerAir.AirAction.None)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Home, Facts(1041, contact: true, hasHold: false)), Is.EqualTo((TeamPincerAir.AirPhase.Strike, TeamPincerAir.AirAction.StrikeDirect)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Home, Facts(1041, live: false, contact: true, hasHold: false)), Is.EqualTo((TeamPincerAir.AirPhase.Home, TeamPincerAir.AirAction.None)));

			// The order is withdrawn: everything in the air goes home.
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Strike, Facts(1200, live: false)), Is.EqualTo((TeamPincerAir.AirPhase.ReturnEnded, TeamPincerAir.AirAction.GoHome)));
			Assert.That(TeamPincerAir.AirSupportStep(TeamPincerAir.AirPhase.Holding, Facts(1000, live: false)), Is.EqualTo((TeamPincerAir.AirPhase.ReturnEnded, TeamPincerAir.AirAction.GoHome)));
		}

		[Test]
		public void TheHoldPointIsTheNearestValidCandidateThenTheSmallerCell()
		{
			Assert.That(TeamPincerAir.PickHold([(40, 900, false), (41, 1600, true), (42, 2500, true)]), Is.EqualTo(1), "the nearest is under anti-air");
			Assert.That(TeamPincerAir.PickHold([(52, 1600, true), (41, 1600, true)]), Is.EqualTo(1), "case 12: equal distance, the smaller cell index");
			Assert.That(TeamPincerAir.PickHold([(40, 900, false), (41, 1600, false)]), Is.EqualTo(-1), "cases 8 and 11: no hold point");
		}

		[Test]
		public void TheSwitchIsOffInCodeAndHasItsOwnRow()
		{
			Assert.That(AblationIds.TeamPincer, Is.EqualTo("team_pincer"));
			var info = System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "source",
				"mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.TeamPincerGate.cs"));
			Assert.That(info, Does.Contain("public readonly bool TeamPincerGateEnabled = false;"));
		}
	}
}
