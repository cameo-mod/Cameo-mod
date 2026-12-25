#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENEMY-HARVESTER-VALUE-01 (USER 12-23: by value, never by number): the enemy army estimate, the target score and the out-earned reaction weigh harvesters by price.
	// A harvester of the standard price gives the numbers of the old count; a 500-credit worker counts half and a 1400-credit harvester 1.4.
	[TestFixture]
	public sealed class EnemyHarvesterValue01Test
	{
		const int Standard = 1000;

		static int Worth(int number, int price) => HarvesterWorthCA.Worth((long)number * price, Standard);

		static EnemyProfile Enemy(int harvesters, int refineries, int price = 0) => new()
		{
			Alive = true,
			NearestCells = 10,
			Harvesters = harvesters,
			Refineries = refineries,
			HarvesterWorth = price > 0 ? Worth(harvesters, price) : -1
		};

		[Test]
		public void TheStandardIsTheMiddlePriceAndAFewCheapTypesDoNotMoveIt()
		{
			Assert.That(HarvesterWorthCA.StandardPrice([500, 1000, 1400]), Is.EqualTo(1000));
			Assert.That(HarvesterWorthCA.StandardPrice([1400, 500, 1000, 1000, 500, 1000]), Is.EqualTo(1000), "any order");
			Assert.That(HarvesterWorthCA.StandardPrice([500, 1000]), Is.EqualTo(500), "the lower of two middle prices");
			Assert.That(HarvesterWorthCA.StandardPrice([0, 0, 1200]), Is.EqualTo(1200), "a type without a price is left out");
			Assert.That(HarvesterWorthCA.StandardPrice([]), Is.EqualTo(HarvesterValueDemandCA.UnpricedValue));

			// The prices of the loaded packs on 12-24: 500-credit workers are nearly as common as 1000-credit trucks, and a few more of them change nothing.
			var loaded = new[] { 250, 300, 600, 1200, 1200, 1200, 1400, 1520, 1560, 1560, 1670, 1670 }
				.Concat(Enumerable.Repeat(500, 10)).Concat(Enumerable.Repeat(1000, 13)).ToArray();
			Assert.That(HarvesterWorthCA.StandardPrice(loaded), Is.EqualTo(1000));
			Assert.That(HarvesterWorthCA.StandardPrice(loaded.Concat(Enumerable.Repeat(500, 4))), Is.EqualTo(1000));
		}

		[Test]
		public void AWorkerCountsHalfAndADearHarvesterMore()
		{
			Assert.That(Worth(1, 1000), Is.EqualTo(HarvesterWorthCA.One));
			Assert.That(Worth(1, 500), Is.EqualTo(500));
			Assert.That(Worth(1, 1400), Is.EqualTo(1400));
			Assert.That(Worth(8, 500), Is.EqualTo(Worth(4, 1000)), "eight workers are worth four trucks");
			Assert.That(Worth(0, 500), Is.EqualTo(0));
			Assert.That(HarvesterWorthCA.Worth(3 * 1670, 1670), Is.EqualTo(3000), "the standard comes from the rules, not from a fixed number");
			Assert.That(HarvesterWorthCA.Worth(long.MaxValue / 2000, 1), Is.GreaterThan(0), "no overflow");
		}

		[Test]
		public void AStandardHarvesterGivesTheOldTargetScore()
		{
			var info = new MasterAiBotModuleInfo();
			for (var harvesters = 0; harvesters < 12; harvesters++)
				for (var refineries = 0; refineries < 5; refineries++)
				{
					var oldTotal = MasterAiBotModule.EconProxy(Enemy(harvesters, refineries)) + MasterAiBotModule.EconProxy(Enemy(3, 2));
					var newTotal = MasterAiBotModule.EconProxy(Enemy(harvesters, refineries, 1000)) + MasterAiBotModule.EconProxy(Enemy(3, 2, 1000));
					Assert.That(MasterAiBotModule.TargetScore(Enemy(harvesters, refineries, 1000), 1000, 0, newTotal, 0, info),
						Is.EqualTo(MasterAiBotModule.TargetScore(Enemy(harvesters, refineries), 1000, 0, oldTotal, 0, info)), $"{harvesters} harvesters, {refineries} refineries");
				}
		}

		[Test]
		public void TheTargetScoreNoLongerPrefersTheEnemyWithMoreCheapWorkers()
		{
			var info = new MasterAiBotModuleInfo();
			int Score(EnemyProfile enemy, EnemyProfile other) =>
				MasterAiBotModule.TargetScore(enemy, 1000, 0, MasterAiBotModule.EconProxy(enemy) + MasterAiBotModule.EconProxy(other), 0, info);

			// Eight 500-credit workers against five 1400-credit harvesters, two refineries each.
			Assert.That(Score(Enemy(8, 2), Enemy(5, 2)), Is.GreaterThan(Score(Enemy(5, 2), Enemy(8, 2))), "by number the workers look richer");
			Assert.That(Score(Enemy(8, 2, 500), Enemy(5, 2, 1400)), Is.LessThan(Score(Enemy(5, 2, 1400), Enemy(8, 2, 500))), "by value they are poorer");
		}

		static long EconRate(int harvesters, int ownHarvesters, bool stale, int unit, int refineries = 0) => new EnemyArmyEstimateCore().Advance(100, 100,
			new EnemyArmyEstimateCore.Inputs(0, refineries, harvesters, 0, 0, ownHarvesters, stale, 0, 1200, 600, 1000, unit)).EconRateMilli;

		[Test]
		public void TheEstimateReadsTheWorthAndKeepsTheOldRateForStandardHarvesters()
		{
			for (var n = 0; n < 20; n++)
				for (var own = 0; own < 20; own += 3)
					Assert.That(EconRate(Worth(n, 1000), Worth(own, 1000), true, HarvesterWorthCA.One, 2), Is.EqualTo(EconRate(n, own, true, 1, 2)), $"{n} seen, {own} own");

			Assert.That(EconRate(Worth(8, 500), 0, false, HarvesterWorthCA.One), Is.EqualTo(EconRate(4, 0, false, 1)), "eight workers earn like four trucks");
			Assert.That(EconRate(Worth(5, 1400), 0, false, HarvesterWorthCA.One), Is.EqualTo(EconRate(7, 0, false, 1)));
			Assert.That(EconRate(0, Worth(8, 500), true, HarvesterWorthCA.One), Is.EqualTo(EconRate(0, 4, true, 1)), "the assumed own harvesters are weighed too");
		}

		[Test]
		public void TheOutEarnedPointsKeepTheirScale()
		{
			int Points(params int[] economies) => HarvesterWorthCA.Points(BuildOrderKnobsEval.EnemyEconomyPerEnemy(economies));
			int ByNumber(params (int Harvesters, int Refineries)[] enemies) =>
				BuildOrderKnobsEval.EnemyEconomyPerEnemy(enemies.Select(e => e.Harvesters + e.Refineries * 2));

			for (var a = 0; a < 9; a++)
				for (var b = 0; b < 9; b++)
					for (var c = 0; c < 9; c++)
						Assert.That(Points(HarvesterWorthCA.Economy(Worth(a, 1000), 1), HarvesterWorthCA.Economy(Worth(b, 1000), 2), HarvesterWorthCA.Economy(Worth(c, 1000), 0)),
							Is.EqualTo(ByNumber((a, 1), (b, 2), (c, 0))), $"{a}, {b}, {c}: the same mean and the same rounding");

			Assert.That(Points(HarvesterWorthCA.Economy(Worth(8, 500), 2)), Is.EqualTo(8), "8 workers and 2 refineries: 4 + 4, by number 12");
			Assert.That(Points(HarvesterWorthCA.Economy(Worth(5, 1400), 2)), Is.EqualTo(11), "5 dear harvesters and 2 refineries: 7 + 4, by number 9");
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void BothSidesAreWeighedFromTheRulesPriceAndTheRowIsOffInCode()
		{
			const string Dir = "mods/Cameo/Traits/BotModules/";
			var master = Source(Dir + "BotSituation.cs");
			Assert.That(new MasterAiBotModuleInfo().EnemyHarvesterValue01, Is.False);
			Assert.That(new EnemyProfile().HarvesterWorth, Is.EqualTo(-1), "off = the number serves");
			Assert.That(master, Does.Contain("fogMemory.HarvesterStandardPrice = HarvesterWorthCA.StandardPrice(player.World.Map.Rules);"));
			Assert.That(master, Does.Contain("var ownHarvesterWorth = HarvesterWorthOf(ownActors);"));
			Assert.That(master, Does.Contain("harvesterValue += HarvesterValueDemandCA.ValueOf(actor.Value);"), "a remembered harvester counts at the price of its type");
			Assert.That(Source(Dir + "BotFogMemory.Estimate.cs"), Does.Contain("harvesterValue += HarvesterValueDemandCA.ValueOf(record.Value);"));
			Assert.That(Source(Dir + "BuildOrderKnobsBotModule.cs"), Does.Contain("ownEconomy = HarvesterWorthCA.Points(HarvesterWorthCA.Economy(situation.OwnHarvesterWorth, ownRefineries));"));

			var armed = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes
				.Where(b => b.Value.Nodes.Any(n => n.Key == "EnemyHarvesterValue01")).Select(b => b.Key);
			Assert.That(armed, Is.EqualTo(new[] { "MasterAiBotModule" }));

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  enemy_harvester_value_01: capability"));
			Assert.That(switches, Does.Contain("    MasterAiBotModule:\n      EnemyHarvesterValue01: true\n"));
		}
	}
}
