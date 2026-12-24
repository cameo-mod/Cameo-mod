#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-EXPANSION-NEXT-01: the refinery coverage probe stops once its answer is certain, and a leg that was cut off is searched again only when a sale could have opened a short way, or when its time is up.
	[TestFixture]
	public sealed class PerfExpansionNext01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void NoRouteWithinTheLimitCostsMoreThanTheBound()
		{
			// Every mix of straight and diagonal steps within the limit, each step on the worst terrain, at the engine's own diagonal cost.
			foreach (var worst in new short[] { 1, 100, 125, 250, 300, 1000 })
				for (var limit = 1; limit <= 40; limit++)
				{
					var bound = RefineryRouteProbe.CostBound(worst, limit);
					for (var diagonal = 0; diagonal * RefineryCoverageOracle.MilliPerDiagonal <= limit * RefineryCoverageOracle.MilliPerCell; diagonal++)
					{
						var straight = (limit * RefineryCoverageOracle.MilliPerCell - diagonal * RefineryCoverageOracle.MilliPerDiagonal) / RefineryCoverageOracle.MilliPerCell;
						Assert.That(straight * worst + diagonal * Exts.MultiplyBySqrtTwo(worst), Is.LessThanOrEqualTo(bound), $"{worst} {limit} {diagonal}");
					}
				}
		}

		[Test]
		public void NoLimitOrNoCostMeansNoBound()
		{
			Assert.That(RefineryRouteProbe.CostBound(250, 10), Is.EqualTo(2750));
			Assert.That(RefineryRouteProbe.CostBound(250, 0), Is.EqualTo(int.MaxValue));
			Assert.That(RefineryRouteProbe.CostBound(0, 10), Is.EqualTo(int.MaxValue));
			Assert.That(RefineryRouteProbe.CostBound(short.MaxValue, int.MaxValue), Is.EqualTo(int.MaxValue), "no overflow");
		}

		static readonly CPos Dock = new(0, 0);
		static readonly CPos Patch = new(8, 0);
		const int LegLimit = 10 * RefineryCoverageOracle.MilliPerCell;
		const int ProbeTick = 1000;

		static readonly int RunsOut = RefineryCoverageOracle.CutOffUntil(ProbeTick, Dock, Patch, true);
		static readonly HashSet<CPos> None = new();

		static RefineryRouteWitness Witness(List<CPos> path, int cutOffUntil = 0) =>
			new(path.Count > 0, RefineryCoverageOracle.RouteLengthMilli(path), 0, 1, cutOffUntil);

		static bool Covers(List<CPos> path) =>
			RefineryCoverageOracle.BothLegsCover(Witness(path), Witness(path), LegLimit);

		static bool Survives(List<CPos> path, HashSet<CPos> added, HashSet<CPos> removed) =>
			RefineryCoverageOracle.WitnessSurvives(Witness(path), path, Dock, Patch, LegLimit, new HashSet<CPos>(added.Concat(removed)), removed, ProbeTick + 1);

		static bool CutOffSurvives(HashSet<CPos> added, HashSet<CPos> removed, int tick = ProbeTick + 1) =>
			RefineryCoverageOracle.WitnessSurvives(Witness(new List<CPos>(), RunsOut), new List<CPos>(), Dock, Patch, LegLimit,
				new HashSet<CPos>(added.Concat(removed)), removed, tick);

		static List<CPos> StraightWay()
		{
			var open = new List<CPos>();
			for (var x = 0; x <= 8; x++)
				open.Add(new CPos(x, 0));

			return open;
		}

		[Test]
		public void ABlockerSoldBetweenTheEndsGetsAFreshSearchAndTheFreshVerdict()
		{
			// Cliffs leave one gap between dock and ore, at (4,0). An own building closed it, so the leg was cut off. Then the building is sold.
			Assert.That(Covers(new List<CPos>()), Is.False, "the verdict of a cut-off leg");
			Assert.That(CutOffSurvives(None, new HashSet<CPos> { new CPos(4, 0) }), Is.False, "searched again");
			Assert.That(Covers(StraightWay()), Is.True, "the new search finds the open way");
		}

		[Test]
		public void AWayOpenedByAWallOrAnEnemyBuildingIsFoundWhenTheTimeIsUpAndNotBefore()
		{
			// The gap at (4,0) was closed by something that is not an own building, and that is gone now. The model only sees the bot building far away.
			var farBuilding = new HashSet<CPos> { new CPos(40, 40) };
			Assert.That(CutOffSurvives(farBuilding, None, ProbeTick + 1), Is.True, "no search");
			Assert.That(CutOffSurvives(farBuilding, None, RunsOut - 1), Is.True, "no search until the last tick");
			Assert.That(CutOffSurvives(farBuilding, None, RunsOut), Is.False, "searched again");
			Assert.That(Covers(StraightWay()), Is.True, "the new search finds the open way");
		}

		[Test]
		public void TheLegsRunOutSpreadOverAFixedWindow()
		{
			var ends = new HashSet<int>();
			for (var x = -10; x <= 10; x++)
				foreach (var outbound in new[] { true, false })
				{
					var end = RefineryCoverageOracle.CutOffUntil(ProbeTick, Dock, new CPos(x, 5), outbound);
					Assert.That(end - ProbeTick, Is.InRange(RefineryCoverageOracle.CutOffTicks, RefineryCoverageOracle.CutOffTicks + RefineryCoverageOracle.CutOffSpreadTicks - 1));
					ends.Add(end);
				}

			Assert.That(RefineryCoverageOracle.CutOffTicks, Is.EqualTo(3000));
			Assert.That(ends, Has.Count.EqualTo(42), "42 legs of one dock, 42 different ticks");
		}

		[Test]
		public void BuildingOnOrSellingFarAwayCostsNoNewSearch()
		{
			Assert.That(CutOffSurvives(new HashSet<CPos> { new CPos(40, 40) }, None), Is.True, "a new building far away");
			Assert.That(CutOffSurvives(new HashSet<CPos> { new CPos(4, 1) }, None), Is.True, "a new building close by: it can only make the way longer");
			Assert.That(CutOffSurvives(None, new HashSet<CPos> { new CPos(40, 40) }), Is.True, "a sale far away");
			Assert.That(CutOffSurvives(None, new HashSet<CPos> { new CPos(4, 3) }), Is.True, "just outside: a way over this cell is 10.5 cells");
			Assert.That(CutOffSurvives(None, new HashSet<CPos> { new CPos(4, 2) }), Is.False, "just inside: 9.7 cells");
		}

		[Test]
		public void EveryCellOfARouteWithinTheLimitCountsAsClose()
		{
			// A bent way of 9.7 cells: up, along, down.
			var route = new List<CPos> { new(0, 0), new(1, 1), new(2, 2), new(3, 2), new(4, 2), new(5, 2), new(6, 2), new(7, 1), new(8, 0) };
			Assert.That(Covers(route), Is.True);
			foreach (var cell in route)
				Assert.That(CutOffSurvives(None, new HashSet<CPos> { cell }), Is.False, cell.ToString());
		}

		[Test]
		public void StoredRoutesAndMissingRoutesKeepTheOldRule()
		{
			var route = new List<CPos> { new(0, 0), new(1, 0), new(2, 0) };
			Assert.That(Survives(route, new HashSet<CPos> { new CPos(5, 5) }, None), Is.True);
			Assert.That(Survives(route, new HashSet<CPos> { new CPos(1, 0) }, None), Is.False);
			Assert.That(Survives(new List<CPos>(), new HashSet<CPos> { new CPos(40, 40) }, None), Is.False, "no route at all: any change, as before");
			Assert.That(Survives(new List<CPos>(), None, None), Is.True, "nothing changed");
		}

		[Test]
		public void ThePlannerUsesTheRulesAndStillAsksForBothLegs()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("outbound ? patch : dock, Info.CoverageRouteLimitCells, out var cutOff);"));
			Assert.That(planner, Does.Contain("cutOff ? RefineryCoverageOracle.CutOffUntil(world.WorldTick, dock, patch, outbound) : 0);"));
			Assert.That(planner.Split("kv.Value.TravelMilli, coverageVersion, kv.Value.CutOffUntil);").Length - 1, Is.EqualTo(2), "a kept answer keeps its end");
			Assert.That(planner, Does.Not.Contain("kv.Value.TravelMilli, coverageVersion);"));
			Assert.That(planner, Does.Contain("var legLimit = Info.CoverageRouteLimitCells * RefineryCoverageOracle.MilliPerCell;"), "the same limit judges the leg");
			Assert.That(planner, Does.Contain("var removed = new HashSet<CPos>(changed.Where(c => !blockers.Contains(c)));"));
			Assert.That(planner, Does.Contain("|| !RefineryCoverageOracle.WitnessSurvives(kv.Value, path, kv.Key.Dock, kv.Key.Patch, "));
			Assert.That(planner, Does.Contain("var inbound = outbound == null ? null : WitnessOrProbe(cells[di], patch, spec, false);\n\t\t\t\t\t\t\t\tif (outbound == null || inbound == null)"),
				"the probe order is unchanged");
		}
	}
}
