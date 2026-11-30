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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// RAID-ROUTE-01 slice S1 (design note 7b4978d5, Fable PASS, Terra PASS_STATIC): the pure pieces, no wiring. Keys, additive route penalty, the first-squad exemption and cap, the candidate pre-rank, the retreat
	/// decision and the learning arithmetic. The world-pair fog tests of section 2.3 land with the grid builder (S3), which is the first code that reads an observation table.
	/// </summary>
	[TestFixture]
	public sealed class RaidRouteS1Test
	{
		static readonly string[] PureFiles = { "RaidRouteKeys.cs", "RaidRouteCost.cs", "RaidRouteCap.cs", "RaidRouteTarget.cs", "RaidRouteRetreat.cs", "RaidRouteLearn.cs" };

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules", "Squads", file)).Replace("\r\n", "\n");

		// ---- keys -----------------------------------------------------------------------------------------------------------------

		[Test]
		public void TheEighteenKeysAreDeclaredInEnumOrderWithPriorsInsideTheirClamps()
		{
			Assert.That(RaidRouteKeys.All.Count, Is.EqualTo(18));
			Assert.That(Enum.GetValues<RaidRouteKey>().Length, Is.EqualTo(18));
			for (var i = 0; i < RaidRouteKeys.All.Count; i++)
			{
				var s = RaidRouteKeys.All[i];
				Assert.That((int)s.Key, Is.EqualTo(i), s.Id);
				Assert.That(s.Id, Does.StartWith("raid_route."));
				Assert.That(s.PriorMilli, Is.InRange(s.MinMilli, s.MaxMilli), s.Id);
				Assert.That(s.MinMilli, Is.LessThan(s.MaxMilli), s.Id);
			}

			Assert.That(RaidRouteKeys.All.Select(s => s.Id).Distinct().Count(), Is.EqualTo(18));
		}

		[Test]
		public void ThePriorsAreTheNumbersOfTheNote()
		{
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.StartTick), Is.EqualTo(3_000_000));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.SquadSize), Is.EqualTo(3000));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.ValueShare), Is.EqualTo(150));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.PThreat), Is.EqualTo(3000));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.POpen), Is.EqualTo(300));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.PUnknown), Is.EqualTo(200));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.TripBudget), Is.EqualTo(2000));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.RetreatRatio), Is.EqualTo(1000));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.LossWindowPct), Is.EqualTo(40_000));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.CooldownTicks), Is.EqualTo(1_500_000));
			Assert.That(RaidRouteKeys.Prior(RaidRouteKey.RefreshTicks), Is.EqualTo(125_000));
		}

		[Test]
		public void OnlyTheThreeCountKeysAreIntegerKeys()
		{
			var ints = RaidRouteKeys.All.Where(s => s.Integer).Select(s => s.Key).ToArray();
			Assert.That(ints, Is.EquivalentTo(new[] { RaidRouteKey.SquadSize, RaidRouteKey.MaxSquadsEarly, RaidRouteKey.EdgeBand }));
		}

		[Test]
		public void EveryLearnedLowerBoundIsAtLeastTheStoredFloorAndOnlyTheRetreatRatioClampStartsBelowIt()
		{
			foreach (var s in RaidRouteKeys.All)
			{
				Assert.That(RaidRouteKeys.LearnedMinMilli(s.Key), Is.GreaterThanOrEqualTo(RaidRouteKeys.StoredFloorMilli), s.Id);
				if (s.Key != RaidRouteKey.RetreatRatio)
					Assert.That(s.MinMilli, Is.GreaterThanOrEqualTo(RaidRouteKeys.StoredFloorMilli), $"{s.Id}: only the retreat ratio has a zero clamp minimum (yaml-only value 0)");
			}

			Assert.That(RaidRouteKeys.Spec(RaidRouteKey.RetreatRatio).MinMilli, Is.EqualTo(0));
			Assert.That(RaidRouteKeys.LearnedMinMilli(RaidRouteKey.RetreatRatio), Is.EqualTo(50), "a learned value never reaches 0");
		}

		[Test]
		public void ThePlayedValueIsClampedThenRoundedToTheKeyResolution()
		{
			Assert.That(RaidRouteKeys.PlayedMilli(RaidRouteKey.RefreshTicks, 999_999), Is.EqualTo(500_000), "clamped to the maximum");
			Assert.That(RaidRouteKeys.PlayedMilli(RaidRouteKey.RefreshTicks, 124_600), Is.EqualTo(125_000), "whole ticks, half up");
			Assert.That(RaidRouteKeys.PlayedMilli(RaidRouteKey.ValueShare, 134), Is.EqualTo(130), "fractions play at 0.01");
			Assert.That(RaidRouteKeys.PlayedMilli(RaidRouteKey.ValueShare, 135), Is.EqualTo(140));
			Assert.That(RaidRouteKeys.PlayedUnits(RaidRouteKey.StartTick, 3_000_000), Is.EqualTo(3000));
		}

		// ---- route penalty (additive, never negative) -----------------------------------------------------------------------------

		[Test]
		public void TheEdgeBandIsTheCheapestClassAndOpenGroundTheMostExpensiveAtThePriors()
		{
			var b = 100;
			var edge = RaidRouteCost.Penalty(RaidCellClass.Edge, 0, b, 300, 200, 3000);
			var unknown = RaidRouteCost.Penalty(RaidCellClass.Unknown, 0, b, 300, 200, 3000);
			var open = RaidRouteCost.Penalty(RaidCellClass.Open, 0, b, 300, 200, 3000);
			Assert.That(edge, Is.EqualTo(0));
			Assert.That(unknown, Is.EqualTo(20));
			Assert.That(open, Is.EqualTo(30));
			Assert.That(edge, Is.LessThan(unknown));
			Assert.That(unknown, Is.LessThan(open));
		}

		[Test]
		public void ThreatAddsAndIsCappedAtFourTimesTheSquadValue()
		{
			var none = RaidRouteCost.Penalty(RaidCellClass.Open, 0, 100, 300, 200, 3000);
			var some = RaidRouteCost.Penalty(RaidCellClass.Open, 500, 100, 300, 200, 3000);
			var cap = RaidRouteCost.Penalty(RaidCellClass.Open, 4000, 100, 300, 200, 3000);
			var beyond = RaidRouteCost.Penalty(RaidCellClass.Open, 40_000, 100, 300, 200, 3000);
			Assert.That(some, Is.GreaterThan(none));
			Assert.That(cap, Is.GreaterThan(some));
			Assert.That(beyond, Is.EqualTo(cap), "the ratio is capped at 4");
			Assert.That(cap, Is.EqualTo(30 + 1200), "B x (0.3 + 3.0 x 4)");
			Assert.That(RaidRouteCost.ThreatRatioMilli(900, 300), Is.EqualTo(3000));
			Assert.That(RaidRouteCost.ThreatRatioMilli(99_999, 300), Is.EqualTo(4000));
			Assert.That(RaidRouteCost.ThreatRatioMilli(0, 300), Is.EqualTo(0));
			Assert.That(RaidRouteCost.ThreatRatioMilli(-5, 300), Is.EqualTo(0));
			Assert.That(RaidRouteCost.ThreatRatioMilli(100, 0), Is.EqualTo(4000), "a non-positive own value counts as 1");
		}

		[Test]
		public void NoCellOfAnyGridReturnsANegativePenaltyAtAnyKeyValue()
		{
			var keys = new[] { RaidRouteKey.POpen, RaidRouteKey.PUnknown, RaidRouteKey.PThreat };
			foreach (var cls in Enum.GetValues<RaidCellClass>())
				foreach (var ratio in new[] { int.MinValue, -1, 0, 1, 999, 4000, 4001, int.MaxValue })
					foreach (var b in new[] { int.MinValue, -3, 0, 1, 100, 1000 })
						foreach (var minmax in new[] { 0, 1 })
						{
							int V(RaidRouteKey k) => minmax == 0 ? RaidRouteKeys.Spec(k).MinMilli : RaidRouteKeys.Spec(k).MaxMilli;
							var p = RaidRouteCost.Penalty(cls, ratio, b, V(keys[0]), V(keys[1]), V(keys[2]));
							Assert.That(p, Is.GreaterThanOrEqualTo(0), $"{cls} ratio {ratio} B {b}");
						}

			Assert.That(RaidRouteCost.Penalty(RaidCellClass.Open, 1000, 100, -500, -500, -500), Is.EqualTo(0), "negative inputs count as 0");
		}

		[Test]
		public void TheEdgeBandIsMeasuredFromTheBoundsAndTheEdgeClassWinsOverFog()
		{
			// Bounds x 0..99, y 0..79.
			Assert.That(RaidRouteCost.InEdgeBand(0, 40, 0, 0, 100, 80, 6), Is.True);
			Assert.That(RaidRouteCost.InEdgeBand(5, 40, 0, 0, 100, 80, 6), Is.True);
			Assert.That(RaidRouteCost.InEdgeBand(6, 40, 0, 0, 100, 80, 6), Is.False);
			Assert.That(RaidRouteCost.InEdgeBand(94, 40, 0, 0, 100, 80, 6), Is.True, "right/bottom are exclusive bounds");
			Assert.That(RaidRouteCost.InEdgeBand(93, 40, 0, 0, 100, 80, 6), Is.False);
			Assert.That(RaidRouteCost.InEdgeBand(50, 74, 0, 0, 100, 80, 6), Is.True);
			Assert.That(RaidRouteCost.InEdgeBand(50, 40, 0, 0, 100, 80, 0), Is.False, "no band");
			Assert.That(RaidRouteCost.Class(true, false), Is.EqualTo(RaidCellClass.Edge));
			Assert.That(RaidRouteCost.Class(false, false), Is.EqualTo(RaidCellClass.Unknown));
			Assert.That(RaidRouteCost.Class(false, true), Is.EqualTo(RaidCellClass.Open));
		}

		[Test]
		public void ThePenaltyIsAFunctionOfItsNumbersOnly()
		{
			// Hand-computed values (B = 100, p_open 0.3, p_unknown 0.2, p_threat 3.0): B x (class + p_threat x ratio), half up. The earlier version compared a call with itself and could not fail (Fable review 3891d101, nit 7).
			Assert.That(RaidRouteCost.Penalty(RaidCellClass.Unknown, 0, 100, 300, 200, 3000), Is.EqualTo(20), "a fogged cell costs the flat constant: 100 x 0.2");
			Assert.That(RaidRouteCost.Penalty(RaidCellClass.Open, 1000, 100, 300, 200, 3000), Is.EqualTo(330), "100 x (0.3 + 3.0 x 1.0)");
			Assert.That(RaidRouteCost.Penalty(RaidCellClass.Edge, 0, 100, 300, 200, 3000), Is.EqualTo(0), "the edge class adds 0");
			Assert.That(RaidRouteCost.Penalty(RaidCellClass.Edge, 1000, 100, 300, 200, 3000), Is.EqualTo(300), "only the threat term remains on an edge cell");
			Assert.That(RaidRouteCost.Penalty(RaidCellClass.Open, -5, -100, -1, -1, -1), Is.EqualTo(0), "negative inputs count as 0, never a negative penalty");

			// The same call twice gives the same number (no hidden state).
			Assert.That(RaidRouteCost.Penalty(RaidCellClass.Open, 1234, 100, 300, 200, 3000), Is.EqualTo(RaidRouteCost.Penalty(RaidCellClass.Open, 1234, 100, 300, 200, 3000)));
		}

		[Test]
		public void TheTripRatioIsPenalizedOverBaseAndANonPositiveBaseIsNeverAdmitted()
		{
			Assert.That(RaidRouteCost.TripRatioMilli(1000, 0), Is.EqualTo(1000));
			Assert.That(RaidRouteCost.TripRatioMilli(1000, 1500), Is.EqualTo(2500));
			Assert.That(RaidRouteCost.WithinBudget(2000, 2000), Is.True);
			Assert.That(RaidRouteCost.WithinBudget(2001, 2000), Is.False);
			Assert.That(RaidRouteCost.WithinBudget(RaidRouteCost.TripRatioMilli(0, 10), 4000), Is.False);
			Assert.That(RaidRouteCost.TripRatioMilli(-5, 10), Is.EqualTo(int.MaxValue));
		}

		// ---- the first-squad exemption and the cap (design note 2.2) --------------------------------------------------------------

		const int Share = 150;

		[Test]
		public void TheFirstSquadOfThreeIsAlwaysAllowedEvenAtAnArmyValueFarBelowTheCap()
		{
			// Test 1: army value 900 with three 300-units. At 15 percent the cap alone would allow 135.
			long pool = 0;
			for (var count = 0; count < 3; count++)
			{
				Assert.That(RaidRouteCap.MayAddUnit(count, RaidRouteCap.ExemptUnits(3), pool, 300, 900, 0, Share), Is.True, $"unit {count + 1}");
				pool += 300;
			}

			Assert.That(RaidRouteCap.Allows(900, 900, 0, Share), Is.False, "the plain cap would refuse the same squad");
		}

		[Test]
		public void AnExtraUnitNeedsTheCapOnTheValueAboveTheExemptFirstSquad()
		{
			// Test 2: army 6000, first squad 900 exempt, pool 900.
			Assert.That(RaidRouteCap.MayAddUnit(3, 3, 900, 300, 6000, 900, Share), Is.True, "1200 <= 900 + 0.15 x 5100 = 1665");
			Assert.That(RaidRouteCap.MayAddUnit(3, 3, 900, 765, 6000, 900, Share), Is.True, "1665 is the edge");
			Assert.That(RaidRouteCap.MayAddUnit(3, 3, 900, 766, 6000, 900, Share), Is.False);
			Assert.That(RaidRouteCap.MayAddUnit(3, 3, 900, 1000, 6000, 900, Share), Is.False, "1900 > 1665");
		}

		[Test]
		public void ASecondSquadGetsNoExemptionWhileTheFirstIsLive()
		{
			// Test 3: the first squad (900) is full; a 4th unit with a small army is refused.
			Assert.That(RaidRouteCap.MayAddUnit(3, 3, 900, 300, 1000, 900, Share), Is.False, "1200 > 900 + 0.15 x 100");
		}

		[Test]
		public void AfterTheWholeFirstSquadIsLostTheNextFirstSquadIsExemptAgain()
		{
			// Test 4: empty pool, empty first squad, exempt value 0.
			Assert.That(RaidRouteCap.ExemptValue(Array.Empty<int>(), 3), Is.EqualTo(0));
			Assert.That(RaidRouteCap.MayAddUnit(0, 3, 0, 300, 450, 0, Share), Is.True);
		}

		[Test]
		public void ALearnedLargerSquadIsExemptOnlyUpToThree()
		{
			// Test 5: squad_size 5 -> three exempt units, units 4 and 5 pass only through the cap.
			Assert.That(RaidRouteCap.ExemptUnits(5), Is.EqualTo(3));
			Assert.That(RaidRouteCap.ExemptUnits(2), Is.EqualTo(2));
			Assert.That(RaidRouteCap.ExemptUnits(0), Is.EqualTo(0));
			Assert.That(RaidRouteCap.ExemptValue(new[] { 300, 300, 300, 500, 500 }, 3), Is.EqualTo(900), "only the first three count");
			Assert.That(RaidRouteCap.MayAddUnit(3, 3, 900, 500, 900, 900, Share), Is.False, "army value equal to the first squad: no room above it");
		}

		[Test]
		public void TheDenominatorIncludesTheUnitsAlreadyPeeledIntoRaidSquads()
		{
			// Test 6: main army 5100 + raid 900 = 6000. Dropping the raid units from the denominator wrongly refuses a unit.
			Assert.That(RaidRouteCap.Allows(900 + 700, 6000, 900, Share), Is.True);
			Assert.That(RaidRouteCap.Allows(900 + 700, 5100, 900, Share), Is.False, "a caller that peels the units out of the denominator shrinks its own cap");
		}

		[Test]
		public void ARefillAfterAPartialLossIsExemptByUnitCount()
		{
			// Test 8: 1 of 3 lost, the first squad holds two units (600); the third place is exempt whatever the army value; a 4th still needs the inequality.
			Assert.That(RaidRouteCap.MayAddUnit(2, 3, 600, 300, 700, RaidRouteCap.ExemptValue(new[] { 300, 300 }, 3), Share), Is.True);
			Assert.That(RaidRouteCap.MayAddUnit(3, 3, 900, 300, 700, 900, Share), Is.False);
		}

		[Test]
		public void TheCapIsPureIntegerMathAndNeverNegative()
		{
			Assert.That(RaidRouteCap.Allows(0, 0, 0, 0), Is.True);
			Assert.That(RaidRouteCap.Allows(1, 0, 0, 150), Is.False);
			Assert.That(RaidRouteCap.Allows(100, 1000, -50, -10), Is.False, "negative inputs count as 0");
			Assert.That(RaidRouteCap.ExemptValue(null, 3), Is.EqualTo(0));
		}

		// ---- candidate pre-rank (design note 2.4) ---------------------------------------------------------------------------------

		[Test]
		public void ACheaplyDefendedValuableTargetRanksFirstAndAFarOneRanksBelowANearOneOfTheSameRatio()
		{
			var rich = new RaidRouteCandidate(1, 1400, 0, 20, false);
			var guarded = new RaidRouteCandidate(2, 1400, 2000, 20, false);
			var far = new RaidRouteCandidate(3, 1400, 0, 80, false);
			var ranked = RaidRouteTarget.PreRank(new[] { guarded, far, rich }, 1000, 700, 40);
			Assert.That(ranked.Select(c => c.Id), Is.EqualTo(new[] { 1, 3, 2 }));
		}

		[Test]
		public void TiesBreakByDistanceThenIdAndTheOrderDoesNotDependOnTheInputOrder()
		{
			var a = new RaidRouteCandidate(7, 1000, 0, 30, false);
			var b = new RaidRouteCandidate(5, 1000, 0, 30, false);
			var c = new RaidRouteCandidate(9, 1000, 0, 20, false);
			var one = RaidRouteTarget.PreRank(new[] { a, b, c }, 1000, 700, 1_000_000).Select(x => x.Id).ToArray();
			var two = RaidRouteTarget.PreRank(new[] { c, b, a }, 1000, 700, 1_000_000).Select(x => x.Id).ToArray();
			Assert.That(one, Is.EqualTo(two));
			Assert.That(one, Is.EqualTo(new[] { 9, 5, 7 }), "equal score: nearer first, then the lower id");
		}

		[Test]
		public void ThePowerWeightIsLowerAndZeroDefenceDividesByTheEpsilon()
		{
			var harvester = new RaidRouteCandidate(1, 1000, 0, 0, false);
			var power = new RaidRouteCandidate(2, 1000, 0, 0, true);
			Assert.That(RaidRouteTarget.ScoreMilli(harvester, 1000, 40), Is.GreaterThan(RaidRouteTarget.ScoreMilli(power, 700, 40)));
			Assert.That(RaidRouteTarget.ScoreMilli(harvester, 1000, 40), Is.EqualTo(1000L * 1000 / RaidRouteTarget.DefenceEpsilon));
			Assert.That(RaidRouteTarget.ScoreMilli(harvester, 1000, 0), Is.GreaterThan(0), "a non-positive scale counts as 1");
		}

		[Test]
		public void PreRankDoesNotChangeItsInputAndAnEmptyListIsEmpty()
		{
			var input = new[] { new RaidRouteCandidate(2, 10, 0, 5, false), new RaidRouteCandidate(1, 99, 0, 5, false) };
			var ranked = RaidRouteTarget.PreRank(input, 1000, 700, 40);
			Assert.That(input[0].Id, Is.EqualTo(2));
			Assert.That(ranked[0].Id, Is.EqualTo(1));
			Assert.That(RaidRouteTarget.PreRank(null, 1000, 700, 40), Is.Empty);
			Assert.That(RaidRouteTarget.MaxSearchesPerPlan, Is.EqualTo(2));
		}

		[Test]
		public void TheDistanceScaleIsDerivedFromTheMapSizeAndAFarCandidateScoresLower()
		{
			Assert.That(RaidRouteTarget.ScaleFromMap(128, 96), Is.EqualTo(64));
			Assert.That(RaidRouteTarget.ScaleFromMap(0, 0), Is.EqualTo(1), "never below 1");
			var near = new RaidRouteCandidate(1, 1000, 0, 10, false);
			var far = new RaidRouteCandidate(2, 1000, 0, 60, false);
			var scale = RaidRouteTarget.ScaleFromMap(128, 96);
			Assert.That(RaidRouteTarget.ScoreMilli(near, 1000, scale), Is.GreaterThan(RaidRouteTarget.ScoreMilli(far, 1000, scale)));
			Assert.That(RaidRouteTarget.ScoreMilli(new RaidRouteCandidate(3, 1000, 0, scale, false), 1000, scale), Is.EqualTo(RaidRouteTarget.ScoreMilli(new RaidRouteCandidate(4, 1000, 0, 0, false), 1000, scale) / 2), "the score halves at the scale distance");
		}

		// ---- retreat (design note 2.5) --------------------------------------------------------------------------------------------

		[Test]
		public void ARealArmyNearTheSquadMakesItRetreatAtTheRatio()
		{
			Assert.That(RaidRouteRetreat.Decide(900, 899, 0, 900, 1000, 40), Is.EqualTo(RaidRetreat.None));
			Assert.That(RaidRouteRetreat.Decide(900, 900, 0, 900, 1000, 40), Is.EqualTo(RaidRetreat.Contact));
			Assert.That(RaidRouteRetreat.Decide(900, 450, 0, 900, 500, 40), Is.EqualTo(RaidRetreat.Contact), "ratio 0.5");
			Assert.That(RaidRouteRetreat.Decide(900, 0, 0, 900, 1000, 40), Is.EqualTo(RaidRetreat.None), "nothing in view");
		}

		[Test]
		public void TheLossWindowRetreatsAtTheLossPercent()
		{
			Assert.That(RaidRouteRetreat.Decide(540, 0, 359, 900, 1000, 40), Is.EqualTo(RaidRetreat.None));
			Assert.That(RaidRouteRetreat.Decide(540, 0, 360, 900, 1000, 40), Is.EqualTo(RaidRetreat.Loss));
			Assert.That(RaidRouteRetreat.Decide(0, 0, 0, 0, 1000, 40), Is.EqualTo(RaidRetreat.None), "no value at the window start");
		}

		[Test]
		public void ARetreatRatioOfZeroSwitchesTheContactRuleOffAndLeavesTheLossWindow()
		{
			Assert.That(RaidRouteRetreat.Decide(900, 99_999, 0, 900, 0, 40), Is.EqualTo(RaidRetreat.None));
			Assert.That(RaidRouteRetreat.Decide(900, 99_999, 400, 900, 0, 40), Is.EqualTo(RaidRetreat.Loss));
		}

		// ---- learning arithmetic (design note 2.6) --------------------------------------------------------------------------------

		[Test]
		public void TheFourValueMeanIsTheGeometricMeanAndUnitValuesGiveTheValue()
		{
			Assert.That(RaidRouteLearn.Aggregate4(2000, 2000, 2000, 2000), Is.EqualTo(2000));
			Assert.That(RaidRouteLearn.Aggregate4(1000, 1000, 1000, 16_000), Is.EqualTo(2000), "(16)^(1/4) = 2");
			Assert.That(RaidRouteLearn.Aggregate3(1000, 1000, 8000), Is.EqualTo(2000));
			Assert.That(RaidRouteLearn.TeamEnemy(1000, 4000), Is.EqualTo(2000));
		}

		[Test]
		public void AStoredValueBelowTheFloorCountsAsTheFloorAndTheMatchupIsClamped()
		{
			Assert.That(RaidRouteLearn.Aggregate4(0, 0, 0, 0), Is.EqualTo(RaidRouteKeys.StoredFloorMilli));
			Assert.That(RaidRouteLearn.Aggregate4(-5, -5, -5, -5), Is.EqualTo(RaidRouteKeys.StoredFloorMilli));
			Assert.That(RaidRouteLearn.Matchup(RaidRouteKey.RetreatRatio, 0, 0, 0, 0), Is.EqualTo(50), "a learned value never reaches 0; the clamp minimum 0 stays a safety clamp");
			Assert.That(RaidRouteLearn.Matchup(RaidRouteKey.TripBudget, 9000, 9000, 9000, 9000), Is.EqualTo(4000), "clamped to the maximum");
			Assert.That(RaidRouteLearn.Matchup(RaidRouteKey.TripBudget, 100, 100, 100, 100), Is.EqualTo(1200), "clamped to the minimum");
		}

		[Test]
		public void TheFourValueMeanEqualsTheThreeValueMeanWhileSIsTheThreeValueResult()
		{
			var triples = new[] { (1000L, 1000L, 1000L), (2000L, 500L, 3100L), (123L, 9999L, 4567L), (3000L, 3000L, 3000L), (50L, 50L, 12_000L) };
			foreach (var (g, f, e) in triples)
			{
				var three = RaidRouteLearn.Aggregate3(g, f, e);
				var four = RaidRouteLearn.Aggregate4(g, f, e, RaidRouteLearn.ObservedStyleStart(g, f, e));
				Assert.That(Math.Abs(four - three), Is.LessThanOrEqualTo(1), $"{g},{f},{e}");
			}
		}

		[Test]
		public void TheIdentityHoldsAfterAStepThatHitsTheStepLimitAndAClamp()
		{
			var key = RaidRouteKey.TripBudget;
			long g = 3900, f = 2000, e = 2500;
			g = RaidRouteLearn.Step(key, g, 2000, -1000, +1, true);   // a large positive step: limited to +10 percent, then clamped at 4000
			Assert.That(g, Is.LessThanOrEqualTo(RaidRouteKeys.Spec(key).MaxMilli));
			f = RaidRouteLearn.Step(key, f, 2000, -1000, +1, true);
			e = RaidRouteLearn.Step(key, e, -1000, 2000, +1, true);
			var three = RaidRouteLearn.Aggregate3(g, f, e);
			var four = RaidRouteLearn.Aggregate4(g, f, e, RaidRouteLearn.ObservedStyleStart(g, f, e));
			Assert.That(Math.Abs(four - three), Is.LessThanOrEqualTo(1));
		}

		[Test]
		public void TheOutcomeIsKilledMinusLostOverTheRaidCostAndNoRaidCostIsNoOutcome()
		{
			Assert.That(RaidRouteLearn.Fitness(600, 300, 900), Is.EqualTo(333));
			Assert.That(RaidRouteLearn.Fitness(0, 900, 900), Is.EqualTo(-1000));
			Assert.That(RaidRouteLearn.Fitness(9000, 0, 900), Is.EqualTo(2000), "clamped at +2");
			Assert.That(RaidRouteLearn.Fitness(100, 0, 0), Is.Null, "a squad that never launched has no outcome");
			Assert.That(RaidRouteLearn.Fitness(100, 0, -5), Is.Null);
		}

		[Test]
		public void SeveralSquadsGiveTheLaunchValueWeightedMeanAndNoSquadGivesNoUpdate()
		{
			var game = RaidRouteLearn.GameFitness(new[] { (1000, 300L), (-1000, 900L) });
			Assert.That(game, Is.EqualTo((1000 * 300 + -1000 * 900) / 1200));
			Assert.That(RaidRouteLearn.GameFitness(Array.Empty<(int, long)>()), Is.Null);
			Assert.That(RaidRouteLearn.GameFitness(null), Is.Null);
			Assert.That(RaidRouteLearn.GameFitness(new[] { (500, 0L) }), Is.Null, "a zero-cost squad has no weight");
		}

		[Test]
		public void AnIntegerKeyAlwaysPlaysOneOffAndIsNotExercisedWhenTheClampHoldsItBack()
		{
			Assert.That(RaidRouteLearn.PlayedBase(RaidRouteKey.SquadSize, 3000), Is.EqualTo(3000));
			Assert.That(RaidRouteLearn.PlayedPerturbed(RaidRouteKey.SquadSize, 3000, +1), Is.EqualTo(4000));
			Assert.That(RaidRouteLearn.PlayedPerturbed(RaidRouteKey.SquadSize, 3000, -1), Is.EqualTo(2000), "never rounded away, unlike a 10 percent perturbation of 3");
			Assert.That(RaidRouteLearn.Exercised(RaidRouteKey.SquadSize, 3000, +1, true), Is.True);
			Assert.That(RaidRouteLearn.Exercised(RaidRouteKey.SquadSize, 2000, -1, true), Is.False, "pushed below the clamp minimum: plays the same 2");
			Assert.That(RaidRouteLearn.Exercised(RaidRouteKey.SquadSize, 6000, +1, true), Is.False, "pushed above the clamp maximum");
		}

		[Test]
		public void ARealKeyIsNotExercisedAtAClampBoundOrWhenNoDecisionReadIt()
		{
			Assert.That(RaidRouteLearn.Exercised(RaidRouteKey.LossWindowPct, 40_000, +1, true), Is.True);
			Assert.That(RaidRouteLearn.PlayedPerturbed(RaidRouteKey.LossWindowPct, 40_000, +1), Is.EqualTo(44_000));
			Assert.That(RaidRouteLearn.PlayedPerturbed(RaidRouteKey.LossWindowPct, 40_000, -1), Is.EqualTo(36_000));
			Assert.That(RaidRouteLearn.Exercised(RaidRouteKey.RefreshTicks, 500_000, +1, true), Is.False, "at the maximum, +10 percent is clamped back");
			Assert.That(RaidRouteLearn.Exercised(RaidRouteKey.LossWindowPct, 40_000, +1, false), Is.False, "no decision read the key");
		}

		[Test]
		public void AStepIsRelativeLimitedToTenPercentFlooredAndClamped()
		{
			var key = RaidRouteKey.LossWindowPct;
			var x = 40_000L;
			var up = RaidRouteLearn.Step(key, x, 1000, 0, +1, true);
			Assert.That(up, Is.EqualTo(40_000 + 1200), "x x 0.03 x (f - b) x u = 40000 x 0.03 = 1200 for f - b = 1");
			var down = RaidRouteLearn.Step(key, x, 1000, 0, -1, true);
			Assert.That(down, Is.EqualTo(40_000 - 1200));
			var big = RaidRouteLearn.Step(key, x, 2000, -1000, +1, true);
			Assert.That(big, Is.EqualTo(40_000 + 3600), "f - b = 3: 3600 < the 4000 limit");

			var limited = RaidRouteLearn.Step(RaidRouteKey.TripBudget, 2000, 2000, -1000, +1, true);
			Assert.That(limited, Is.EqualTo(2000 + 180), "0.03 x 3 x 2000 = 180, inside +10 percent (200)");

			var atMax = RaidRouteLearn.Step(RaidRouteKey.TripBudget, 4000, 2000, -1000, +1, true);
			Assert.That(atMax, Is.EqualTo(4000), "clamped at the key maximum");

			var floor = RaidRouteLearn.Step(RaidRouteKey.RetreatRatio, 52, 0, 2000, +1, true);
			Assert.That(floor, Is.EqualTo(RaidRouteKeys.StoredFloorMilli), "a learned retreat ratio stops at 0.05");
		}

		[Test]
		public void AnIntegerKeyStepsInUnitsLimitedToHalfAUnit()
		{
			var small = RaidRouteLearn.Step(RaidRouteKey.SquadSize, 3000, 1000, 0, +1, true);
			Assert.That(small, Is.EqualTo(3000 + 300), "0.3 x (f - b) = 0.3 units");
			var limited = RaidRouteLearn.Step(RaidRouteKey.SquadSize, 3000, 2000, -1000, +1, true);
			Assert.That(limited, Is.EqualTo(3000 + 500), "0.9 units limited to 0.5");
			var min = RaidRouteLearn.Step(RaidRouteKey.SquadSize, 2000, 2000, -1000, -1, true);
			Assert.That(min, Is.EqualTo(2000), "clamped at the minimum of 2");
		}

		[Test]
		public void ASmallStoredValueStillStepsOnSmallEvidenceAndANegativeOneDoesNotThrow()
		{
			// value_share is stored at 150 milli: a truncated step was 0 unless |f - b| >= 223 milli (Fable review 3891d101, finding 2).
			var up = RaidRouteLearn.Step(RaidRouteKey.ValueShare, 150, 100, 0, +1, true);
			Assert.That(up, Is.EqualTo(151), "0.45 of a milli-unit rounds to 0, evidence moves it by one");
			var down = RaidRouteLearn.Step(RaidRouteKey.ValueShare, 150, -100, 0, +1, true);
			Assert.That(down, Is.EqualTo(149));
			Assert.That(RaidRouteLearn.Step(RaidRouteKey.ValueShare, 150, 0, 0, +1, true), Is.EqualTo(150), "no evidence (f == b) is a zero step");
			Assert.That(RaidRouteLearn.Step(RaidRouteKey.ValueShare, 150, 100, 0, 0, true), Is.EqualTo(150), "a zero perturbation is no evidence about the key");
			Assert.That(RaidRouteLearn.Step(RaidRouteKey.ValueShare, 150, 2000, -1000, +1, true), Is.EqualTo(150 + 14), "0.03 x 3 x 150 = 13.5 rounds half away from zero to 14, inside the +-15 limit");
			Assert.DoesNotThrow(() => RaidRouteLearn.Step(RaidRouteKey.ValueShare, -5, 1000, 0, +1, true));
			Assert.That(RaidRouteLearn.Step(RaidRouteKey.ValueShare, -5, 1000, 0, +1, true), Is.GreaterThanOrEqualTo(RaidRouteKeys.LearnedMinMilli(RaidRouteKey.ValueShare)));
		}

		[Test]
		public void AKeyThatWasNotExercisedChangesNothing()
		{
			Assert.That(RaidRouteLearn.Step(RaidRouteKey.LossWindowPct, 40_000, 2000, -1000, +1, false), Is.EqualTo(40_000));
			Assert.That(RaidRouteLearn.Step(RaidRouteKey.SquadSize, 3000, 2000, -1000, +1, false), Is.EqualTo(3000));
		}

		[Test]
		public void TheBaselineIsAMovingAverage()
		{
			Assert.That(RaidRouteLearn.Baseline(0, 1000), Is.EqualTo(100));
			Assert.That(RaidRouteLearn.Baseline(500, 500), Is.EqualTo(500));
			Assert.That(RaidRouteLearn.Baseline(1000, -1000), Is.EqualTo(800));
		}

		// ---- source pins ----------------------------------------------------------------------------------------------------------

		[Test]
		public void ThePureFilesReadNothingFromTheGame()
		{
			foreach (var file in PureFiles)
			{
				var src = Source(file);
				foreach (var token in new[] { "World", "Random", "DateTime", "Stopwatch", "TickCount", "Actors", "FindActors", "Trait<", "BlockedByActor", "IPathFinder", "FrozenActor", "CanBeViewedByPlayer" })
					Assert.That(src, Does.Not.Contain(token), $"{file} must stay pure: {token}");
			}
		}

		[Test]
		public void ThePenaltyClampsEveryInputAtZeroSoItCannotGoNegative()
		{
			var src = Source("RaidRouteCost.cs");
			Assert.That(src, Does.Contain("Math.Max(0, stepCost)"));
			Assert.That(src, Does.Contain("Math.Max(0, pOpenMilli)"));
			Assert.That(src, Does.Contain("Math.Max(0, pUnknownMilli)"));
			Assert.That(src, Does.Contain("Math.Max(0, pThreatMilli)"));
		}
	}
}
