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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// HARASS-LANES S1+S2 (design 47b71876, S0 be8f7576; row raid_lanes_pick): the pure rules of the raid lane pick (seeded reproducibility, spread, the
	/// repeat penalty, the dedupe, the exploration floor, the clamps) and the source pins of the switch, its arming and the switch-off paths.
	/// </summary>
	[TestFixture]
	public class RaidLanes01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		// A synthetic 5-lane start pair at the priors: a short middle lane that the main army also uses, two medium lanes and two longer edge lanes.
		// At the priors the probabilities are about 0.163 / 0.213 / 0.233 / 0.178 / 0.213 (hand-computed in the design note of this test).
		static RaidLanes.Features[] FiveLanes(IReadOnlyList<double> recency = null)
		{
			double R(int i) => recency == null ? 0.0 : recency[i];
			return new[]
			{
				new RaidLanes.Features(1.00, 0.0, 0.0, 0.6, R(0), 0.0),
				new RaidLanes.Features(1.15, 0.3, 0.0, 0.0, R(1), 0.0),
				new RaidLanes.Features(1.30, 0.8, 0.0, 0.0, R(2), 0.0),
				new RaidLanes.Features(1.25, 0.1, 0.0, 0.0, R(3), 0.0),
				new RaidLanes.Features(1.45, 0.9, 0.0, 0.0, R(4), 0.0),
			};
		}

		// The production stream shape: lobby seed, a player salt and the module key nameof(RaidLanes).
		static MersenneTwister Draws(int seed) => new(BotRng.ModuleSeed(BotRng.PlayerSeed(seed, 3), nameof(RaidLanes)));

		static int[] Sequence(int seed, int picks)
		{
			var rng = Draws(seed);
			var recency = new double[5];
			var result = new int[picks];
			for (var n = 0; n < picks; n++)
			{
				var p = RaidLanes.Probabilities(FiveLanes(recency), RaidLanes.Priors.Default);
				var i = RaidLanes.Pick(p, hi => rng.Next(hi));
				result[n] = i;
				recency[i] += 1.0;
			}

			return result;
		}

		[Test]
		public void TheSameSeedAndDrawSequenceGiveTheSamePicks()
		{
			for (var seed = 0; seed < 10; seed++)
				Assert.That(Sequence(seed * 7919 - 31, 30), Is.EqualTo(Sequence(seed * 7919 - 31, 30)), "seed " + seed);

			var distinct = Enumerable.Range(0, 10).Select(s => string.Join(",", Sequence(s * 7919 - 31, 30))).Distinct().Count();
			Assert.That(distinct, Is.GreaterThan(1), "different seeds give different play");
		}

		[Test]
		public void OverFortySeededStreamsNoLaneTakesMoreThanFortyOrLessThanFivePercent()
		{
			var p = RaidLanes.Probabilities(FiveLanes(), RaidLanes.Priors.Default);
			Assert.That(p.Sum(), Is.EqualTo(1.0).Within(1e-9));
			foreach (var x in p)
				Assert.That(x, Is.InRange(0.12, 0.30), "the priors spread an early pick over the lanes");

			var counts = new int[5];
			var total = 0;
			for (var seed = 1; seed <= 40; seed++)
			{
				var rng = Draws(seed);
				for (var n = 0; n < 25; n++)
				{
					counts[RaidLanes.Pick(p, hi => rng.Next(hi))]++;
					total++;
				}
			}

			for (var i = 0; i < counts.Length; i++)
			{
				Assert.That(counts[i], Is.LessThanOrEqualTo(total * 40 / 100), "lane " + i + " takes more than 40 percent");
				Assert.That(counts[i], Is.GreaterThanOrEqualTo(total * 5 / 100), "lane " + i + " takes less than 5 percent");
			}
		}

		[Test]
		public void TheRepeatPenaltyMovesTheSecondPickToAnotherLane()
		{
			// Analytic: after one own raid on a lane its chance of a repeat is far below the 20 percent of a uniform pick.
			for (var lane = 0; lane < 5; lane++)
			{
				var recency = new double[5];
				recency[lane] = 1.0;
				var p = RaidLanes.Probabilities(FiveLanes(recency), RaidLanes.Priors.Default);
				Assert.That(p[lane], Is.LessThan(0.15), "repeat chance of lane " + lane);
			}

			const int Seeds = 200;
			var moved = 0;
			for (var seed = 1; seed <= Seeds; seed++)
			{
				var rng = Draws(seed);
				var first = RaidLanes.Pick(RaidLanes.Probabilities(FiveLanes(), RaidLanes.Priors.Default), hi => rng.Next(hi));
				var recency = new double[5];
				recency[first] = 1.0;
				var second = RaidLanes.Pick(RaidLanes.Probabilities(FiveLanes(recency), RaidLanes.Priors.Default), hi => rng.Next(hi));
				if (second != first)
					moved++;
			}

			Assert.That(moved, Is.GreaterThanOrEqualTo(Seeds * 80 / 100), "the second raid of a game takes another lane in at least 80 percent of seeds");
		}

		[Test]
		public void TheDedupeDropsARouteOverlappingAKeptLaneAndKeepsDistinctOnes()
		{
			var a = Enumerable.Range(1, 10).ToArray();
			var b = Enumerable.Range(1, 6).Concat(Enumerable.Range(20, 4)).ToArray(); // 6 of 10 in a: 60 percent
			var c = new[] { 1, 2 }.Concat(Enumerable.Range(30, 8)).ToArray(); // 2 of 10 in a: 20 percent
			var d = c.ToArray(); // a copy of c: 100 percent
			var e = Array.Empty<int>();
			var f = Enumerable.Range(1, 5).Concat(Enumerable.Range(50, 5)).ToArray(); // exactly 50 percent: dropped (at least overlapMax)

			Assert.That(RaidLanes.OverlapPct(b, a), Is.EqualTo(60));
			Assert.That(RaidLanes.OverlapPct(c, a), Is.EqualTo(20));
			Assert.That(RaidLanes.Dedupe(new[] { a, b, c, d, e, f }, 50, 6), Is.EqualTo(new[] { 0, 2 }));
			Assert.That(RaidLanes.Dedupe(new[] { a, c, b }, 70, 6), Is.EqualTo(new[] { 0, 1, 2 }), "60 percent is below a 70 percent bar");
			Assert.That(RaidLanes.Dedupe(new[] { a, c, b }, 70, 2), Is.EqualTo(new[] { 0, 1 }), "laneMax caps the set");

			// On geometry: two lanes that share their ends but split in the middle survive; a lane that runs along another one is dropped.
			var west = Buckets((0, 0), (10, 30), (0, 60));
			var east = Buckets((0, 0), (40, 30), (0, 60));
			var westAgain = Buckets((0, 0), (11, 30), (1, 60));
			Assert.That(RaidLanes.Dedupe(new[] { west, east, westAgain }, 50, 6), Is.EqualTo(new[] { 0, 1 }));
		}

		static int[] Buckets(params (int X, int Y)[] waypoints) => RaidLanes.Buckets(RaidLanes.Densify(waypoints), 4);

		[Test]
		public void EveryLaneKeepsTheExplorationFloor()
		{
			var priorsSets = new[]
			{
				RaidLanes.Priors.Default,
				RaidLanes.Priors.Clamp(-5, 5, -5, -5, -5, -5, 0.25, 0.10),
				RaidLanes.Priors.Clamp(-5, 5, -5, -5, -5, -5, 0.25, 0.01), // eps clamps up to 0.05
			};

			for (var k = 1; k <= 6; k++)
			{
				var features = new RaidLanes.Features[k];
				for (var i = 0; i < k; i++)
					features[i] = new RaidLanes.Features(1.0 + i, i % 2, i == 0 ? 1.0 : 0.0, i == k - 1 ? 1.0 : 0.0, i, 3.0 * i);

				foreach (var priors in priorsSets)
				{
					var p = RaidLanes.Probabilities(features, priors);
					Assert.That(p.Length, Is.EqualTo(k));
					Assert.That(p.Sum(), Is.EqualTo(1.0).Within(1e-9));
					var floor = Math.Max(RaidLanes.ExploreFloorMin, priors.ExploreFloor) / k;
					foreach (var x in p)
						Assert.That(x, Is.GreaterThanOrEqualTo(floor - 1e-12), "p_i >= eps / K at K = " + k);
				}
			}

			Assert.That(RaidLanes.Probabilities(Array.Empty<RaidLanes.Features>(), RaidLanes.Priors.Default), Is.Empty);
		}

		[Test]
		public void ThePriorsAreClampedAtReadTime()
		{
			var low = RaidLanes.Priors.Clamp(-9, 9, -7, 6, -5.5, 5.5, 0.1, 0.01);
			Assert.That(low.ThetaLen, Is.EqualTo(-5.0));
			Assert.That(low.ThetaEdge, Is.EqualTo(5.0));
			Assert.That(low.ThetaExposure, Is.EqualTo(-5.0));
			Assert.That(low.ThetaMain, Is.EqualTo(5.0));
			Assert.That(low.ThetaRepeat, Is.EqualTo(-5.0));
			Assert.That(low.ThetaAlly, Is.EqualTo(5.0));
			Assert.That(low.Temperature, Is.EqualTo(0.25));
			Assert.That(low.ExploreFloor, Is.EqualTo(0.05), "the fixed safety floor");

			var high = RaidLanes.Priors.Clamp(0, 0, 0, 0, 0, 0, 10, 2);
			Assert.That(high.Temperature, Is.EqualTo(4.0));
			Assert.That(high.ExploreFloor, Is.EqualTo(1.0));

			var nan = RaidLanes.Priors.Clamp(double.NaN, 0, 0, 0, 0, 0, double.NaN, double.NaN);
			Assert.That(nan.ThetaLen, Is.EqualTo(-5.0));
			Assert.That(nan.Temperature, Is.EqualTo(0.25));
			Assert.That(nan.ExploreFloor, Is.EqualTo(0.05));

			var info = new SquadManagerBotModuleCAInfo();
			var fromInfo = RaidLanes.Priors.FromInfo(info.RaidLaneThetaLen, info.RaidLaneThetaEdge, info.RaidLaneThetaExposure, info.RaidLaneThetaMain,
				info.RaidLaneThetaRepeat, info.RaidLaneThetaAlly, info.RaidLaneTemperature, info.RaidLaneExploreFloorPct);
			var def = RaidLanes.Priors.Default;
			Assert.That(fromInfo.ThetaLen, Is.EqualTo(def.ThetaLen).Within(1e-12));
			Assert.That(fromInfo.ThetaLen, Is.EqualTo(-1.0).Within(1e-12));
			Assert.That(fromInfo.ThetaEdge, Is.EqualTo(0.5).Within(1e-12));
			Assert.That(fromInfo.ThetaExposure, Is.EqualTo(-1.5).Within(1e-12));
			Assert.That(fromInfo.ThetaMain, Is.EqualTo(-0.5).Within(1e-12));
			Assert.That(fromInfo.ThetaRepeat, Is.EqualTo(-1.0).Within(1e-12));
			Assert.That(fromInfo.ThetaAlly, Is.EqualTo(-0.5).Within(1e-12));
			Assert.That(fromInfo.Temperature, Is.EqualTo(1.0).Within(1e-12));
			Assert.That(fromInfo.ExploreFloor, Is.EqualTo(0.10).Within(1e-12));
			Assert.That(RaidLanes.Priors.FromInfo(0, 0, 0, 0, 0, 0, 1, 1).ExploreFloor, Is.EqualTo(0.05), "a yaml eps of 1 percent still reads as the 5 percent floor");
		}

		[Test]
		public void ThePickMakesExactlyOneDrawAndNoneForAnEmptyList()
		{
			var calls = 0;
			int Draw(int hi)
			{
				calls++;
				Assert.That(hi, Is.GreaterThan(0));
				return hi - 1;
			}

			var p = RaidLanes.Probabilities(FiveLanes(), RaidLanes.Priors.Default);
			Assert.That(RaidLanes.Pick(p, Draw), Is.EqualTo(4), "the last weight unit is the last lane");
			Assert.That(calls, Is.EqualTo(1));
			Assert.That(RaidLanes.Pick(p, _ => 0), Is.EqualTo(0));
			Assert.That(RaidLanes.Pick(Array.Empty<double>(), Draw), Is.EqualTo(-1));
			Assert.That(calls, Is.EqualTo(1), "no draw for an empty list");
			Assert.That(RaidLanes.Weights(new[] { 0.0, 1e-12, 0.5 }), Is.EqualTo(new[] { 1, 1, RaidLanes.WeightScale / 2 }));
		}

		[Test]
		public void TheGeometryHelpersAreIntegerAndDeterministic()
		{
			var dense = RaidLanes.Densify(new[] { (0, 0), (4, 2), (4, 6) });
			Assert.That(dense.First(), Is.EqualTo((0, 0)));
			Assert.That(dense.Last(), Is.EqualTo((4, 6)));
			Assert.That(dense.Count, Is.EqualTo(4 + 4 + 1), "one cell per Chebyshev step, each join once");
			Assert.That(RaidLanes.PathLength(new[] { (0, 0), (4, 2), (4, 6) }), Is.EqualTo(8));
			Assert.That(RaidLanes.LenRatios(new[] { 100, 150, 0 }), Is.EqualTo(new[] { 1.0, 1.5, 1.0 }));
			Assert.That(RaidLanes.NormalizeExposure(new long[] { 0, 50, 200 }), Is.EqualTo(new[] { 0.0, 0.25, 1.0 }));
			Assert.That(RaidLanes.NormalizeExposure(new long[] { 0, 0 }), Is.EqualTo(new[] { 0.0, 0.0 }), "nothing remembered = no exposure");

			// A 100 x 100 map: a lane along the top edge is all edge, one down the middle is none.
			var top = RaidLanes.Densify(new[] { (10, 2), (90, 2) });
			var middle = RaidLanes.Densify(new[] { (50, 10), (50, 90) });
			Assert.That(RaidLanes.EdgeFraction(top, 0, 0, 100, 100, 6), Is.EqualTo(1.0));
			Assert.That(RaidLanes.EdgeFraction(middle, 0, 0, 100, 100, 6), Is.EqualTo(0.0));

			Assert.That(RaidLanes.Decay(1.0, 4500, 4500), Is.EqualTo(0.5).Within(1e-12));
			Assert.That(RaidLanes.Decay(1.0, 0, 4500), Is.EqualTo(1.0));
			Assert.That(RaidLanes.Window(new[] { (0, 0), (10, 0), (20, 0), (30, 0) }, 1, 1, 19, 3), Is.EqualTo((0, 2)));
			Assert.That(RaidLanes.CompactProbabilities(new[] { 0.1634, 0.5, 0.3366 }), Is.EqualTo("163/500/337"));
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInTheSixPersonalitiesAndHasItsOwnRow()
		{
			Assert.That(new SquadManagerBotModuleCAInfo().RaidLanesPick, Is.False);
			Assert.That(AblationIds.RaidLanes, Is.EqualTo("raid_lanes_pick"));
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tRaidLanesPick: true$").Count, Is.EqualTo(6), "the six personality squad blocks");
			var switches = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("  raid_lanes_pick: capability").And.Contain("      RaidLanesPick: true"));

			var world = RepoFile(Bots + "SquadManagerBotModuleCA.RaidLanes.cs");
			Assert.That(world, Does.Contain("internal bool RaidLanesOn => Info.RaidLanesPick && !ablateRaidLanes.Off(Player, AblationIds.RaidLanes);"));
		}

		[Test]
		public void TheDrawsComeOnlyFromTheModulesOwnStreamAndTheSwitchOffPathsAreTheOldCode()
		{
			var pure = RepoFile(Bots + "Squads/RaidLanes.cs");
			var world = RepoFile(Bots + "SquadManagerBotModuleCA.RaidLanes.cs");
			foreach (var text in new[] { pure, world })
			{
				Assert.That(text, Does.Not.Contain("SharedRandom"), "no draw on the shared world stream (desync guard)");
				Assert.That(text, Does.Not.Contain("LocalRandom"));
			}

			Assert.That(pure, Does.Not.Contain("BotRng"), "the pure rules take the draw as an argument");
			Assert.That(Regex.Matches(world, Regex.Escape("BotRng.For(")).Count, Is.EqualTo(2), "one pick site each for the squads and TankSneak");
			Assert.That(Regex.Matches(world, Regex.Escape("BotRng.For(Player, nameof(RaidLanes)).Next(n)")).Count, Is.EqualTo(2));

			// Guerrilla/Harass: the old two-route coin flip is kept intact for the switch-off path.
			var ground = RepoFile(Bots + "Squads/States/GroundStatesCA.cs");
			Assert.That(ground, Does.Contain("routes = routes.Skip(Math.Max(0, routes.Count - 2)).Take(2).ToList();"));
			Assert.That(ground, Does.Contain("var chosen = routes.Random(BotRng.For(owner.Bot, nameof(GroundUnitsAttackMoveStateCA)));"));
			Assert.That(ground, Does.Contain("owner.SquadManager.RaidLanesOn\n\t\t\t\t\t\t\t? owner.SquadManager.RaidLaneRoute(owner, leader.Actor, locomotor, startCell, targetCell)"));

			// TankSneak: the old ChooseArc runs whenever the lane pick is off or answers null.
			var sneak = RepoFile(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(sneak, Does.Contain("var arc = m.RaidLanesOn ? m.RaidLanesSneakArc(ring, from, to, leader.Location, dest) : null;\n\t\t\t\tarc ??= TankSneak.ChooseArc(ring, from, to, p => m.TankSneakExposure(new CPos(p.X, p.Y)));"));

			// The existing route search is unchanged for its other callers; the lane set uses the new wide-exclusion variant.
			var utils = RepoFile("OpenRA.Mods.CA/AIUtils.cs");
			Assert.That(utils, Does.Contain("&& node != route.ElementAtOrDefault(1)\n\t\t\t\t\t\t&& node != route.ElementAtOrDefault(2)\n\t\t\t\t\t\t&& node != route.ElementAtOrDefault(route.Count - 2))"));
			Assert.That(utils, Does.Contain("public static List<List<CPos>> FindDistinctRoutesWide("));
			Assert.That(world, Does.Contain("AIUtils.FindDistinctRoutesWide(World, locomotor, from, to, laneMax + 2, Info.RaidLaneEndRadius);"));

			// Fog-honest: the exposure is the seat's merged threat grid; an enemy's board entries are never read.
			Assert.That(world, Does.Contain("sum += TankSneakExposure(new CPos(p.X, p.Y));"));
			Assert.That(world, Does.Contain("if (!mine && (use.Owner == null || !use.Owner.IsAlliedWith(Player)))\n\t\t\t\t\tcontinue;"));

			// DEV rows only under CAMEO_DEV_LOGGING.
			Assert.That(Regex.Matches(world, Regex.Escape("[Conditional(\"CAMEO_DEV_LOGGING\")]")).Count, Is.EqualTo(2));
		}

		[Test]
		public void TheSneakEdgeCutIsAPriorAndALateWarmBuildsOnePairPerTick()
		{
			// Fable F1 (R_RAIDLANES_270B0E09_FABLE_01): the TankSneak lane filter reads a prior, not a fixed 0.5.
			Assert.That(new SquadManagerBotModuleCAInfo().RaidLaneSneakEdgeMinPct, Is.EqualTo(50));
			var world = RepoFile(Bots + "SquadManagerBotModuleCA.RaidLanes.cs");
			Assert.That(world, Does.Contain("if (lane.Arc || lane.Edge * 100 < Math.Clamp(Info.RaidLaneSneakEdgeMinPct, 0, 100))"));
			Assert.That(world, Does.Not.Contain("lane.Edge < 0.5"));

			// Fable F2 (PERF RULE): a first tick at or after the warm window builds at most one start pair per bot tick, never the rest in one burst.
			Assert.That(world, Does.Contain("var budget = now >= RaidLaneWarmLastTick ? Math.Min(1, remaining) :"));
		}
	}
}
