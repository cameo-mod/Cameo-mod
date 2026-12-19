#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ARMY-BRAIN-01 S1 (ARMY_BRAIN_DESIGN_02.md, 3.1 - 3.4): the fight model, the multipliers and the slots. Pure, no world.
	[TestFixture]
	public class ArmyBrainFormulaTest
	{
		sealed class Roles : IBotUnitRoles
		{
			public IReadOnlyDictionary<string, HashSet<string>> RoleMembers { get; } = new Dictionary<string, HashSet<string>>();
			public IReadOnlyDictionary<string, HashSet<string>> ActorRoles { get; } =
				new Dictionary<string, HashSet<string>> { ["dual"] = [BotUnitRole.Support, BotUnitRole.Transport] };
			public string PrimaryRoleOf(string name) => BotUnitRole.Frontline;
		}

		[TestCase(50, false, 100)]
		[TestCase(50, true, 50)]
		[TestCase(130, false, 130)]
		[TestCase(130, true, 130)]
		public void FirstCopyOnlyChangesProduction(int raw, bool built, int expected)
		{
			Assert.That(BotFightQuote.ProductionPercent(raw, built), Is.EqualTo(expected));
		}

		[Test]
		public void TypedExchangeReconcilesEachWinningBucketBeforeTrim()
		{
			var a = Unit("dual", 100, 100, 10, 4, 60);
			var b = Unit("target", 100, 100, 5, 4, 60);
			var c = Unit("static", 50, 20, 1, 5, 0);
			var mobile = new ArmyBucket(80, 100, [new(b, 80)], [new(b, 100)]);
			var fixedDefence = new ArmyBucket(50, 30, [new(c, 50)], [new(c, 30)]);
			var input = new ArmyProjection(20, mobile, fixedDefence, 300, [new(1, a, 75, true)], new Roles(), new HashSet<string>());
			Assert.That(BotFightQuote.ArmyExchange.TryCreate(input, 20, 250, 250, out var quote), Is.True);
			Assert.That(quote.LocatedValue, Is.EqualTo(BotFightQuote.EnemyAt(80, 100, 50, 30, 0, 0)));
			Assert.That(quote.Unlocated, Is.EqualTo(300));
			var role = quote.Roles[BotUnitRole.Frontline];
			Assert.That(role.RemainingHp, Is.EqualTo(75));
			Assert.That(role.Providers, Is.EqualTo(1));
			Assert.That(role.DamagePerTick[b.Name], Is.EqualTo(a.DamagePerTickAgainst(b)));
			Assert.That(BotFightQuote.ArmyExchange.TryCreate(input, 21, 250, 250, out _), Is.False);
			var missing = input with { Mobile = mobile with { RememberedTypes = null } };
			Assert.That(BotFightQuote.ArmyExchange.TryCreate(missing, 20, 250, 250, out _), Is.False);
			var wrong = input with { Mobile = mobile with { RememberedTypes = [new(b, 99)] } };
			Assert.That(BotFightQuote.ArmyExchange.TryCreate(wrong, 20, 250, 250, out _), Is.False);
			var duplicate = input with { Live = [new(1, a, 75, true), new(1, a, 75, true)] };
			Assert.That(BotFightQuote.ArmyExchange.TryCreate(duplicate, 20, 250, 250, out _), Is.False);
		}

		[TestCase(0, 0, 1.0, 0.0, 0.0)]
		[TestCase(1, 0, 100.0, 1.0, 0.0)]
		[TestCase(0, 1, 0.0, 0.0, 1.0)]
		[TestCase(1, 1, 1.0, 0.0, 0.0)]
		[TestCase(2, 1, 4.0, 0.8660254037844386, 0.0)]
		[TestCase(1, 2, 0.25, 0.0, 0.8660254037844386)]
		public void ExistingPredictOverloadsKeepFrozenResults(int left, int right, double ratio, double own, double enemy)
		{
			var unit = Unit("mirror", 100, 100, 10, 4, 60);
			var expected = new BotCombatPredictor.Prediction(ratio, own, enemy);
			Assert.That(BotCombatPredictor.Predict(left * 10, left * 100, right * 10, right * 100), Is.EqualTo(expected));
			Assert.That(BotCombatPredictor.Predict([(unit, left)], [(unit, right)]), Is.EqualTo(expected));
			BotCombatPredictor.EvaluateArmy(Side((unit, left)), Side((unit, right)), 250);
			Assert.That(BotCombatPredictor.Predict([(unit, left)], [(unit, right)]), Is.EqualTo(expected));
		}

		static readonly BitSet<TargetableType> Ground = new("Ground");
		static readonly BitSet<TargetableType> Air = new("Air");
		static readonly BitSet<TargetableType> None = default;

		static BotUnitProfile Unit(string name, int cost, int hp, double dpt, int rangeCells, int speed,
			BitSet<TargetableType>? hits = null, BitSet<TargetableType>? targets = null, bool aircraft = false)
		{
			var weapons = dpt > 0 ? new[] { new BotWeaponProfile(dpt, WDist.FromCells(rangeCells), hits ?? Ground, None, null) } : [];
			return new BotUnitProfile(name, cost, hp, "None", speed, aircraft, false, targets ?? Ground, weapons);
		}

		static List<(BotUnitProfile Unit, double Count)> Side(params (BotUnitProfile Unit, double Count)[] units) => units.ToList();

		[Test]
		public void FreeFireIsTheRangeAdvantageOverTheTargetSpeed()
		{
			var artillery = Unit("arty", 1000, 200, 5, 8, 40);
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			Assert.That(BotCombatPredictor.FreeFireTicks(artillery, tank, 250), Is.EqualTo(3 * 1024 / 64.0));
			Assert.That(BotCombatPredictor.FreeFireTicks(tank, artillery, 250), Is.EqualTo(0), "the shorter range has no free fire");
			Assert.That(BotCombatPredictor.FreeFireTicks(artillery, tank, 20), Is.EqualTo(20), "capped");
			Assert.That(BotCombatPredictor.FreeFireTicks(tank, tank, 250), Is.EqualTo(0), "equal range");
			Assert.That(BotCombatPredictor.FreeFireTicks(artillery, tank, 0), Is.EqualTo(0), "cap 0 switches the term off");
		}

		[Test]
		public void FreeFireIsTheCapAgainstAnImmobileOrHelplessTarget()
		{
			var artillery = Unit("arty", 1000, 200, 5, 8, 40);
			var turret = Unit("turret", 600, 600, 8, 6, 0);
			var helicopter = Unit("heli", 1200, 200, 6, 5, 120, Ground, Air, true);
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			Assert.That(BotCombatPredictor.FreeFireTicks(artillery, turret, 250), Is.EqualTo(250), "a defence cannot close the gap");
			Assert.That(BotCombatPredictor.FreeFireTicks(helicopter, tank, 250), Is.EqualTo(250), "the tank cannot answer at all");
			Assert.That(BotCombatPredictor.FreeFireTicks(tank, helicopter, 250), Is.EqualTo(0), "no weapon reaches");
		}

		[Test]
		public void AUnitThatCannotTargetTheEnemyDestroysNothing()
		{
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			var helicopter = Unit("heli", 1200, 200, 6, 5, 120, Ground, Air, true);
			var outcome = BotCombatPredictor.EvaluateArmy(Side((tank, 5)), Side((helicopter, 3)), 250);
			Assert.That(outcome.Destroyed, Is.EqualTo(0));
			Assert.That(outcome.Lost, Is.GreaterThan(0));

			var reverse = BotCombatPredictor.EvaluateArmy(Side((helicopter, 3)), Side((tank, 5)), 250);
			Assert.That(reverse.Lost, Is.EqualTo(0), "helicopters counter tanks that cannot shoot air");
			Assert.That(reverse.Destroyed, Is.EqualTo(5 * 800).Within(1e-6));
		}

		[Test]
		public void DamageGoesOnlyToWhatCanBeHit()
		{
			// The tank cannot hit the helicopter, so all of its damage goes to the enemy tank instead of being wasted on the air unit.
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			var enemyTank = Unit("etank", 800, 400, 5, 5, 64);
			var helicopter = Unit("heli", 1200, 200, 0, 5, 120, Ground, Air, true);
			var alone = BotCombatPredictor.EvaluateArmy(Side((tank, 4)), Side((enemyTank, 2)), 0);
			var withAir = BotCombatPredictor.EvaluateArmy(Side((tank, 4)), Side((enemyTank, 2), (helicopter, 2)), 0);
			Assert.That(withAir.Destroyed, Is.EqualTo(alone.Destroyed).Within(1e-6), "the unarmed air unit nobody can hit is not destroyed");
			Assert.That(withAir.Lost, Is.EqualTo(alone.Lost).Within(1e-6));
		}

		[Test]
		public void UnansweredFireScalesWithTheAttackerThatCannotBeHit()
		{
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			var enemyTank = Unit("etank", 800, 400, 5, 5, 64);
			var gunship = Unit("heli", 1200, 200, 6, 5, 120, Ground, Air, true);

			// One remembered helicopter among enemy tanks costs a few tanks, not the army (Sonnet FIX on the first draft).
			var alone = BotCombatPredictor.EvaluateArmy(Side((tank, 30)), Side((enemyTank, 10)), 0, null, 250);
			var one = BotCombatPredictor.EvaluateArmy(Side((tank, 30)), Side((enemyTank, 10), (gunship, 1)), 0, null, 250);
			Assert.That(one.Destroyed, Is.EqualTo(10 * 800).Within(1e-6), "the helicopter survives");
			Assert.That(one.Lost - alone.Lost, Is.EqualTo(6 * 250 / 400.0 * 800).Within(1e-6), "1 x 6 damage x 250 ticks = 3.75 tanks");
			Assert.That(one.Lost, Is.LessThan(30 * 800 / 3.0), "most tanks survive");

			// Thirty helicopters over ten tanks: everything is lost.
			var many = BotCombatPredictor.EvaluateArmy(Side((tank, 10)), Side((gunship, 30)), 0, null, 250);
			Assert.That(many.Lost, Is.EqualTo(10 * 800).Within(1e-6));
			Assert.That(many.Destroyed, Is.EqualTo(0));

			// Horizon 0 switches the phase off; a negative horizon is the free-fire cap.
			var none = BotCombatPredictor.EvaluateArmy(Side((tank, 30)), Side((enemyTank, 10), (gunship, 1)), 0, null, 0);
			Assert.That(none.Lost, Is.EqualTo(alone.Lost).Within(1e-6));
		}

		[Test]
		public void AnEscortThatCanHitTheAttackerBringsItIntoTheFight()
		{
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			var enemyTank = Unit("etank", 800, 400, 5, 5, 64);
			var gunship = Unit("heli", 1200, 200, 6, 5, 120, Ground, Air, true);
			var antiAir = Unit("aa", 800, 300, 6, 6, 60, Air);
			var escorted = BotCombatPredictor.EvaluateArmy(Side((tank, 6), (antiAir, 2)), Side((enemyTank, 2), (gunship, 1)), 0, null, 250);
			Assert.That(escorted.Destroyed, Is.EqualTo(2 * 800 + 1200).Within(1e-6));
		}

		[Test]
		public void TheGainOfAntiAirRisesWithTheAircraftSeen()
		{
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			var gunship = Unit("heli", 1200, 200, 6, 5, 120, Ground, Air, true);
			var antiAir = Unit("aa", 800, 300, 6, 6, 60, Air);
			var own = Side((tank, 10));
			double GainAgainst(int helicopters)
			{
				var enemy = Side((gunship, helicopters));
				return BotCombatPredictor.Gain(antiAir, own, enemy, BotCombatPredictor.EvaluateArmy(own, enemy, 0, null, 250).Net, 2000, 8, 0, null, 250);
			}

			Assert.That(GainAgainst(1), Is.GreaterThan(0));
			Assert.That(GainAgainst(5), Is.GreaterThan(GainAgainst(1)));
		}

		[Test]
		public void AnEmptySideGivesNoOutcome()
		{
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			Assert.That(BotCombatPredictor.EvaluateArmy(Side(), Side((tank, 2)), 250), Is.EqualTo(default(BotCombatPredictor.Outcome)));
			Assert.That(BotCombatPredictor.EvaluateArmy(Side((tank, 2)), Side(), 250), Is.EqualTo(default(BotCombatPredictor.Outcome)));
		}

		[Test]
		public void OutrangingADefenceGainsMoreThanTheSameDamageAtShortRange()
		{
			// Same cost, hit points and damage; only the range differs. The turret outranges the short one and is outranged by the long one.
			var turret = Unit("turret", 600, 800, 10, 6, 0);
			var longRange = Unit("arty", 1000, 200, 6, 9, 40);
			var shortRange = Unit("brawler", 1000, 200, 6, 4, 40);
			var enemy = Side((turret, 3));
			var own = Side();
			var art = BotCombatPredictor.Gain(longRange, own, enemy, 0, 2000, 8, 250);
			var brawl = BotCombatPredictor.Gain(shortRange, own, enemy, 0, 2000, 8, 250);
			Assert.That(art, Is.GreaterThan(brawl));
		}

		[Test]
		public void ACandidateThatCanHitTheEnemyGainsMoreThanOneThatCannot()
		{
			var helicopter = Unit("heli", 1200, 200, 6, 5, 120, Ground, Air, true);
			var antiAir = Unit("aa", 800, 300, 6, 6, 60, Air);
			var tank = Unit("tank", 800, 300, 6, 6, 60);
			var enemy = Side((helicopter, 4));
			Assert.That(BotCombatPredictor.Gain(antiAir, Side(), enemy, 0, 2000, 8, 250),
				Is.GreaterThan(BotCombatPredictor.Gain(tank, Side(), enemy, 0, 2000, 8, 250)));
		}

		[Test]
		public void TheGainIsMarginalOnTheCurrentArmy()
		{
			// The candidate is merged into its own entry, and the gain is the change against the given base result.
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			var enemyTank = Unit("etank", 800, 400, 5, 5, 64);
			var own = Side((tank, 2));
			var enemy = Side((enemyTank, 4));
			var baseNet = BotCombatPredictor.EvaluateArmy(own, enemy, 250).Net;
			var gain = BotCombatPredictor.Gain(tank, own, enemy, baseNet, 1600, 8, 250);
			var expected = (BotCombatPredictor.EvaluateArmy(Side((tank, 4)), enemy, 250).Net - baseNet) / (2 * 800.0);
			Assert.That(gain, Is.EqualTo(expected).Within(1e-9));
			Assert.That(own, Has.Count.EqualTo(1), "the army list is not changed");
			Assert.That(own[0].Count, Is.EqualTo(2));
		}

		[Test]
		public void ThePairCacheDoesNotChangeTheResult()
		{
			var artillery = Unit("arty", 1000, 200, 5, 8, 40);
			var tank = Unit("tank", 800, 400, 5, 5, 64);
			var turret = Unit("turret", 600, 800, 10, 6, 0);
			var helicopter = Unit("heli", 1200, 200, 6, 5, 120, new BitSet<TargetableType>("Ground", "Air"), Air, true);
			var own = Side((artillery, 2), (tank, 3));
			var enemy = Side((turret, 2), (helicopter, 1), (tank, 2));
			var cache = new ArmyPairCache(250);
			var plain = BotCombatPredictor.EvaluateArmy(own, enemy, 250);
			Assert.That(BotCombatPredictor.EvaluateArmy(own, enemy, 250, cache), Is.EqualTo(plain));
			Assert.That(BotCombatPredictor.EvaluateArmy(own, enemy, 250, cache), Is.EqualTo(plain), "second call, from the cache");
		}

		[TestCase(2000, 100, 8, 8)]
		[TestCase(2000, 2000, 8, 1)]
		[TestCase(2000, 5000, 8, 1)]
		[TestCase(2000, 700, 8, 3)]
		[TestCase(2000, 0, 8, 1)]
		[TestCase(2000, 100, 0, 1)]
		public void TheTestStepIsCapped(int stepCost, int unitCost, int maxCount, int expected)
		{
			Assert.That(BotCombatPredictor.StepCount(stepCost, unitCost, maxCount), Is.EqualTo(expected));
		}

		static int[] Multipliers(double[] gains, int gain = 60, int min = 50, int max = 300, int band = 250)
		{
			var percents = new int[gains.Length];
			BotCombatPredictor.Multipliers(gains, gain, min, max, band, percents);
			return percents;
		}

		[Test]
		public void EqualGainsAreNeutral()
		{
			Assert.That(Multipliers([3.5, 3.5, 3.5, 3.5]), Is.All.EqualTo(100));
			Assert.That(Multipliers([0, 0, 0]), Is.All.EqualTo(100));
			Assert.That(Multipliers([7]), Is.All.EqualTo(100), "one candidate");
			Assert.That(Multipliers([]), Is.Empty);
		}

		[Test]
		public void TheMultiplierFollowsTheRankNotTheSize()
		{
			// gain 60: the best gets +60, the worst -60, the middle stays; a huge gain gets no more than the top rank.
			Assert.That(Multipliers([1, 2, 3], min: 10), Is.EqualTo(new[] { 40, 100, 160 }));
			Assert.That(Multipliers([1, 2, 3000], min: 10), Is.EqualTo(new[] { 40, 100, 160 }));
			Assert.That(Multipliers([-5, -1, 4], min: 10), Is.EqualTo(new[] { 40, 100, 160 }), "negative gains rank the same way");
		}

		[Test]
		public void TheMultiplierIsClampedAndNeverZero()
		{
			Assert.That(Multipliers([1, 2, 3]), Is.EqualTo(new[] { 50, 100, 160 }), "minimum 50");
			Assert.That(Multipliers([1, 2, 3], gain: 500, min: 50, max: 300), Is.EqualTo(new[] { 50, 100, 300 }));
			Assert.That(Multipliers([1, 2, 3], gain: 500, min: 1, max: 300).Min(), Is.GreaterThan(0));
		}

		[Test]
		public void TiesShareARank()
		{
			Assert.That(Multipliers([1, 1, 3], min: 10), Is.EqualTo(new[] { 70, 70, 160 }));
		}

		[Test]
		public void NearlyEqualGainsStayNearNeutral()
		{
			// spread 1 over a mean size of 100.5 with a band of 250 permille: 4% of the full swing.
			Assert.That(Multipliers([100, 101]), Is.EqualTo(new[] { 98, 102 }));
			Assert.That(Multipliers([100, 101], band: 0), Is.EqualTo(new[] { 50, 160 }), "band 0 = no dead band");
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void PercentileIsTheNearestRankBelow()
		{
			Assert.That(ArmySlots.Percentile([10, 20, 30, 40, 50], 0), Is.EqualTo(10));
			Assert.That(ArmySlots.Percentile([50, 10, 40, 20, 30], 50), Is.EqualTo(30));
			Assert.That(ArmySlots.Percentile([10, 20, 30, 40, 50], 75), Is.EqualTo(40));
			Assert.That(ArmySlots.Percentile([10, 20, 30, 40, 50], 100), Is.EqualTo(50));
			Assert.That(ArmySlots.Percentile([], 50), Is.EqualTo(int.MaxValue));
		}

		[Test]
		public void SlotsComeFromTheCutPoints()
		{
			var slots = new ArmySlots(frontHpPerCost: 500, backRange: 7000, fastSpeed: 90);
			Assert.That(slots.Classify(new ArmySlotFacts(600, 5000, 50, false, true)), Is.EqualTo(ArmySlot.Front));
			Assert.That(slots.Classify(new ArmySlotFacts(200, 8000, 40, false, true)), Is.EqualTo(ArmySlot.Back));
			Assert.That(slots.Classify(new ArmySlotFacts(200, 5000, 100, false, true)), Is.EqualTo(ArmySlot.Fast));
			Assert.That(slots.Classify(new ArmySlotFacts(200, 5000, 50, false, true)), Is.EqualTo(ArmySlot.Line));
			Assert.That(slots.Classify(new ArmySlotFacts(600, 8000, 50, false, true)), Is.EqualTo(ArmySlot.Line), "durable and long-ranged: neither front nor back");
			Assert.That(slots.Classify(new ArmySlotFacts(600, 8000, 100, true, true)), Is.EqualTo(ArmySlot.Air));
			Assert.That(slots.Classify(new ArmySlotFacts(600, 0, 100, false, false)), Is.EqualTo(ArmySlot.Support));
		}

		[Test]
		public void TheCutPointsDoNotDependOnTheOrderOfThePopulation()
		{
			var population = new[]
			{
				ArmySlotFacts.Of(Unit("rifle", 100, 50, 1, 4, 56)),
				ArmySlotFacts.Of(Unit("tank", 800, 400, 5, 6, 64)),
				ArmySlotFacts.Of(Unit("heavy", 1500, 1200, 7, 5, 40)),
				ArmySlotFacts.Of(Unit("arty", 1000, 200, 5, 9, 40)),
				ArmySlotFacts.Of(Unit("buggy", 500, 150, 2, 4, 120)),
				ArmySlotFacts.Of(Unit("truck", 500, 200, 0, 0, 80)),
				ArmySlotFacts.Of(Unit("heli", 1200, 200, 6, 5, 150, Ground, Air, true)),
			};

			var a = ArmySlots.From(population, 60, 75, 75);
			var b = ArmySlots.From(population.Reverse(), 60, 75, 75);
			Assert.That((b.FrontHpPerCost, b.BackRange, b.FastSpeed), Is.EqualTo((a.FrontHpPerCost, a.BackRange, a.FastSpeed)));

			// The same cut points classify every type, whatever subset a faction can build.
			Assert.That(a.Classify(population[3]), Is.EqualTo(ArmySlot.Back));
			Assert.That(a.Classify(population[2]), Is.EqualTo(ArmySlot.Front));
			Assert.That(a.Classify(population[4]), Is.EqualTo(ArmySlot.Fast));
			Assert.That(a.Classify(population[5]), Is.EqualTo(ArmySlot.Support));
			Assert.That(a.Classify(population[6]), Is.EqualTo(ArmySlot.Air));
		}
#endif
		// Terra FIX 2: a pool larger than the per-call bound, rolled once per refresh. Every candidate gets a gain and none is starved.
		[Test]
		public void SparseRollsOverALargePoolReachEveryCandidate()
		{
			const int Pool = 20, Budget = 6, MaxAge = 8;
			var names = Enumerable.Range(0, Pool).Select(i => "unit" + i).ToArray();
			var cache = new ArmyGainCache();
			var runs = new int[Pool];
			var lastRun = new int[Pool];
			var known = 0;
			for (var refresh = 1; refresh <= 40; refresh++)
			{
				cache.Advance(MaxAge);
				var done = cache.Fill(Pool, i => names[i], Budget, i =>
				{
					runs[i]++;
					Assert.That(refresh - lastRun[i], Is.LessThanOrEqualTo(4), "no candidate waits longer than a full round (20 / 6, rounded up)");
					lastRun[i] = refresh;
					return i;
				});

				Assert.That(done, Is.EqualTo(Budget));
				known = names.Count(n => cache.TryGet(n, MaxAge, out _));
				if (refresh >= 4)
					Assert.That(known, Is.EqualTo(Pool), "ranked from the fourth roll on, and it stays ranked");
			}

			Assert.That(runs.Min(), Is.GreaterThanOrEqualTo(10), "every candidate is recomputed at least every fourth roll (ties go by pool order)");
			Assert.That(cache.TryGet("unit7", MaxAge, out var gain) && gain == 7.0, Is.True);
		}

		// Terra note on ffbba961 (Orchestrator ruling 2026-11-29): the budget scales with the pool, so one roll per refresh keeps every type ranked.
		[TestCase(54, 6)]
		[TestCase(55, 7)]
		[TestCase(120, 14)]
		public void ALargePoolRollingOncePerRefreshKeepsEveryTypeRanked(int pool, int expectedBudget)
		{
			const int Default = 6, MaxAge = 8;
			var budget = ArmyGainCache.Budget(Default, pool, MaxAge);
			Assert.That(budget, Is.EqualTo(expectedBudget));

			var names = Enumerable.Range(0, pool).Select(i => "unit" + i).ToArray();
			var cache = new ArmyGainCache();
			for (var refresh = 1; refresh <= 60; refresh++)
			{
				cache.Advance(MaxAge);
				cache.Fill(pool, i => names[i], budget, i => i);
				if (refresh >= MaxAge + 1)
					Assert.That(names.Count(n => cache.TryGet(n, MaxAge, out _)), Is.EqualTo(pool), "every type has a gain from the ninth roll on, refresh " + refresh);
			}
		}

		[Test]
		public void TheDefaultBudgetLeavesAPoolOf55Unranked()
		{
			// The case the scaling closes: 6 gains per refresh over 55 types, each gain living 9 refreshes.
			var names = Enumerable.Range(0, 55).Select(i => "unit" + i).ToArray();
			var cache = new ArmyGainCache();
			var worst = 55;
			for (var refresh = 1; refresh <= 60; refresh++)
			{
				cache.Advance(8);
				cache.Fill(55, i => names[i], 6, i => i);
				if (refresh >= 10)
					worst = System.Math.Min(worst, names.Count(n => cache.TryGet(n, 8, out _)));
			}

			Assert.That(worst, Is.LessThan(55));
			Assert.That(ArmyGainCache.Budget(6, 20, 8), Is.EqualTo(6), "a small pool keeps the default");
			Assert.That(ArmyGainCache.Budget(0, 0, 0), Is.EqualTo(1));
		}

		[Test]
		public void SeveralCallsInOneRefreshComputeEachGainOnce()
		{
			var names = Enumerable.Range(0, 10).Select(i => "unit" + i).ToArray();
			var cache = new ArmyGainCache();
			cache.Advance(8);
			var runs = 0;
			Assert.That(cache.Fill(10, i => names[i], 6, _ => runs++), Is.EqualTo(6));
			Assert.That(names.Take(6).All(n => cache.TryGet(n, 8, out _)), Is.True, "pool order among equally old candidates");
			Assert.That(cache.TryGet("unit6", 8, out _), Is.False);
			Assert.That(cache.Fill(10, i => names[i], 6, _ => runs++), Is.EqualTo(4));
			Assert.That(cache.Fill(10, i => names[i], 6, _ => runs++), Is.EqualTo(0), "nothing is computed twice in one refresh");
			Assert.That(runs, Is.EqualTo(10));
		}

		[Test]
		public void AGainOlderThanTheBoundIsUnknownAndDropped()
		{
			var cache = new ArmyGainCache();
			cache.Advance(2);
			cache.Fill(1, _ => "tank", 1, _ => 5.0);
			cache.Advance(2);
			cache.Advance(2);
			Assert.That(cache.TryGet("tank", 2, out var gain) && gain == 5.0, Is.True, "two refreshes old is still a stand-in");
			cache.Advance(2);
			Assert.That(cache.TryGet("tank", 2, out _), Is.False);
			Assert.That(cache.Count, Is.EqualTo(0));
		}

		[Test]
		public void TheRowIdIsFixed()
		{
			Assert.That(AblationIds.ArmyBrainFormula, Is.EqualTo("ab_formula"));
		}
	}
}
