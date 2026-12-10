#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-EXP-ENG-01 item 1 (row perf_field_proximity): the bucket grid gives the same values as the plain per-field scans of the planner's replan, so the same field is chosen.
	// The synthetic base is seeded; the benchmark prints plain and indexed milliseconds for 50 / 200 / 800 buildings (no timing assertion: the numbers go in the report).
	[TestFixture]
	public sealed class ProximityGridTest
	{
		const int GuardRadius = 7;
		const int ClaimRadius = 6;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static List<CPos> Cells(Random rng, int count, int span, int origin) =>
			Enumerable.Range(0, count).Select(_ => new CPos(origin + rng.Next(span), origin + rng.Next(span))).ToList();

		// The plain values, exactly as the replan computes them with the row off.
		static (int Distance, int AnyDistance, int Guard, bool Claimed) Plain(CPos center, CPos other, List<CPos> buildings, List<CPos> allBuildings, List<(CPos Cell, int Value)> guards, List<CPos> refineries) =>
			(buildings.Min(c => (c - center).Length),
				allBuildings.Min(c => (c - center).Length),
				guards.Where(g => (g.Cell - center).LengthSquared <= GuardRadius * GuardRadius).Sum(g => g.Value),
				refineries.Any(r => (r - center).LengthSquared <= ClaimRadius * ClaimRadius) || refineries.Any(r => (r - other).LengthSquared <= ClaimRadius * ClaimRadius));

		sealed class Grids
		{
			public ProximityGrid Buildings;
			public ProximityGrid All;
			public ProximityGrid Guards;
			public ProximityGrid Refineries;

			public Grids(List<CPos> buildings, List<CPos> allBuildings, List<(CPos Cell, int Value)> guards, List<CPos> refineries)
			{
				Buildings = new ProximityGrid(buildings);
				All = new ProximityGrid(allBuildings);
				Guards = new ProximityGrid(guards.Select(g => g.Cell).ToList(), guards.Select(g => g.Value).ToList());
				Refineries = new ProximityGrid(refineries);
			}

			public (int Distance, int AnyDistance, int Guard, bool Claimed) Read(CPos center, CPos other)
			{
				Buildings.TryNearestLength(center, out var distance);
				All.TryNearestLength(center, out var anyDistance);
				return (distance, anyDistance, Guards.SumWithin(center, GuardRadius * GuardRadius),
					Refineries.AnyWithin(center, ClaimRadius * ClaimRadius) || Refineries.AnyWithin(other, ClaimRadius * ClaimRadius));
			}
		}

		// A stand-in for Score(): any deterministic function of the four values; the chosen field is the argmax with the lowest index winning a tie, like the sorted list's head.
		static int Pick(IEnumerable<(int Distance, int AnyDistance, int Guard, bool Claimed)> reads)
		{
			var best = -1;
			var bestScore = long.MinValue;
			var i = 0;
			foreach (var r in reads)
			{
				var score = r.Claimed ? long.MinValue + 1 : 100000L - r.Distance * 37 - r.AnyDistance * 11 + r.Guard * 3;
				if (score > bestScore)
				{
					bestScore = score;
					best = i;
				}

				i++;
			}

			return best;
		}

		[TestCase(1, 5, 40, 0)]
		[TestCase(2, 50, 96, 0)]
		[TestCase(3, 200, 128, 0)]
		[TestCase(4, 800, 128, 0)]
		[TestCase(5, 200, 128, -64)]
		[TestCase(6, 3, 20, -10)]
		public void TheGridGivesTheSameValuesAndTheSameChosenFieldAsThePlainScans(int seed, int count, int span, int origin)
		{
			var rng = new Random(seed);
			var buildings = Cells(rng, count, span, origin);
			var allBuildings = buildings.Concat(Cells(rng, count / 4 + 1, span, origin)).ToList();
			var guards = Cells(rng, Math.Max(2, count / 6), span, origin).Select(c => (Cell: c, Value: 10 + rng.Next(90))).ToList();
			var refineries = Cells(rng, Math.Max(1, count / 10), span, origin);
			var grids = new Grids(buildings, allBuildings, guards, refineries);

			var fields = Enumerable.Range(0, 120).Select(_ => (Center: new CPos(origin - 20 + rng.Next(span + 40), origin - 20 + rng.Next(span + 40)), Other: new CPos(origin + rng.Next(span), origin + rng.Next(span)))).ToList();
			var plain = fields.Select(f => Plain(f.Center, f.Other, buildings, allBuildings, guards, refineries)).ToList();
			var indexed = fields.Select(f => grids.Read(f.Center, f.Other)).ToList();

			Assert.That(indexed, Is.EqualTo(plain), "every field reads the same four values");
			Assert.That(Pick(indexed), Is.EqualTo(Pick(plain)), "so the same field is chosen");
		}

		[Test]
		public void EdgeCases()
		{
			var empty = new ProximityGrid(new List<CPos>());
			Assert.That(empty.TryNearestLength(new CPos(3, 3), out _), Is.False, "an empty set has no nearest (the plain Min() would throw, the caller keeps the plain path)");
			Assert.That(empty.AnyWithin(new CPos(0, 0), 100), Is.False);

			var one = new ProximityGrid(new List<CPos> { new CPos(5, 5) }, new List<int> { 7 });
			Assert.That(one.TryNearestLength(new CPos(5, 5), out var zero) && zero == 0, Is.True, "the same cell is distance 0");
			Assert.That(one.SumWithin(new CPos(5, 5), 0), Is.EqualTo(7), "radius 0 includes the cell itself");
			Assert.That(one.SumWithin(new CPos(5, 6), 0), Is.EqualTo(0));
			Assert.That(one.SumWithin(new CPos(5, 6), 1), Is.EqualTo(7), "radius squared 1 is inclusive");
			Assert.That(one.TryNearestLength(new CPos(500, -500), out var far) && far == (new CPos(5, 5) - new CPos(500, -500)).Length, Is.True, "a query far outside the set still finds it");

			// A point on a bucket border and a negative-coordinate point: the bucket arithmetic must not lose either.
			var border = new List<CPos> { new CPos(7, 7), new CPos(8, 8), new CPos(-1, -1), new CPos(-8, -8), new CPos(-9, -9) };
			var grid = new ProximityGrid(border);
			foreach (var q in new[] { new CPos(0, 0), new CPos(-1, 0), new CPos(8, 7), new CPos(-9, -8), new CPos(15, 15) })
			{
				grid.TryNearestLength(q, out var got);
				Assert.That(got, Is.EqualTo(border.Min(c => (c - q).Length)), "query " + q);
			}
		}

		[Test]
		public void Benchmark()
		{
			foreach (var count in new[] { 50, 200, 800 })
			{
				var rng = new Random(count);
				var span = 24 + count / 4;
				var buildings = Cells(rng, count, span, 0);
				var allBuildings = buildings.Concat(Cells(rng, count / 4, span, 0)).ToList();
				var guards = Cells(rng, count / 6 + 2, span, 0).Select(c => (Cell: c, Value: 10 + rng.Next(90))).ToList();
				var refineries = Cells(rng, count / 10 + 1, span, 0);
				var fields = Enumerable.Range(0, 150).Select(_ => (Center: new CPos(rng.Next(span), rng.Next(span)), Other: new CPos(rng.Next(span), rng.Next(span)))).ToList();

				// warm up, then time five replans of 150 fields each
				foreach (var f in fields)
					Plain(f.Center, f.Other, buildings, allBuildings, guards, refineries);

				var watch = Stopwatch.StartNew();
				for (var rep = 0; rep < 5; rep++)
					foreach (var f in fields)
						Plain(f.Center, f.Other, buildings, allBuildings, guards, refineries);

				var plainMs = watch.Elapsed.TotalMilliseconds / 5;

				watch.Restart();
				for (var rep = 0; rep < 5; rep++)
				{
					var grids = new Grids(buildings, allBuildings, guards, refineries); // the build is part of the indexed cost: once per replan
					foreach (var f in fields)
						grids.Read(f.Center, f.Other);
				}

				var indexedMs = watch.Elapsed.TotalMilliseconds / 5;
				TestContext.Out.WriteLine($"PERF-EXP-ENG-01 item1 buildings={count} fields=150 plain_ms_per_replan={plainMs:F3} indexed_ms_per_replan={indexedMs:F3}");
				Assert.That(indexedMs, Is.GreaterThanOrEqualTo(0));
			}
		}

		[Test]
		public void TheReplanReadsThroughTheGridOnlyWithTheRowOnAndTheRowIsRegistered()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool PerfFieldProximity = false;"), "off in code");
			Assert.That(planner, Does.Contain("if (Info.PerfFieldProximity)\n\t\t\t{\n\t\t\t\tgridBuildings = new ProximityGrid(buildingCells);"));
			Assert.That(planner, Does.Contain("var distance = gridBuildings != null && gridBuildings.TryNearestLength(center, out var nearestBuilding)\n\t\t\t\t\t? nearestBuilding\n\t\t\t\t\t: buildingCells.Min(c => (c - center).Length);"));
			Assert.That(planner, Does.Contain("gridGuards.SumWithin(center, guardRadiusSquared)"));
			Assert.That(planner, Does.Contain("gridRefineries.AnyWithin(center, claimRadiusSquared) || gridRefineries.AnyWithin(initialCenters[i], claimRadiusSquared)"));
			Assert.That(planner, Does.Contain("allBuildingCells.Min(c => (c - center).Length)"), "the plain fallback stays");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(yaml, "PerfFieldProximity:").Count, Is.EqualTo(1));
			Assert.That(yaml, Does.Contain("\n\t\tPerfFieldProximity: true\n"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  perf_field_proximity: neutral"));
			Assert.That(switches, Does.Contain("\n  perf_field_proximity:  "));
			Assert.That(switches, Does.Contain("      PerfFieldProximity: true"));
		}

		// PERF-EXP-ENG-01 item 3 (row perf_capture_prefilter): the engineer's random-owner scan tests the actor type for a CaptureManager before the
		// fog judgment. The later stage requires a CaptureManager anyway, so the candidates and their order are unchanged; the priority pass is NOT
		// prefiltered (a priority-listed actor without a CaptureManager still takes an attempt there today).
		[Test]
		public void TheEngineerCaptureScanPrefiltersByTraitOnlyWithTheRowOnAndTheRowIsRegistered()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			Assert.That(engineer, Does.Contain("public readonly bool PerfCapturePrefilter = false;"), "off in code");
			Assert.That(engineer, Does.Contain("var options = world.Actors.Where(a => (!Info.PerfCapturePrefilter || a.Info.HasTraitInfo<CaptureManagerInfo>()) && Judge(a, out var judged) && judged == randPlayer);"));
			Assert.That(engineer, Does.Contain("var captureManager = target.TraitOrDefault<CaptureManager>();\n\t\t\t\t\t\treturn captureManager != null && remaining.Any("), "the later stage still requires a CaptureManager");
			Assert.That(engineer, Does.Contain("var priorityTargets = world.Actors.Where(a =>\n\t\t\t\t\tpriorityCapturableTypes.Contains"), "the priority pass is untouched");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(yaml, "PerfCapturePrefilter:").Count, Is.EqualTo(1));
			Assert.That(yaml, Does.Contain("\n\t\tPerfCapturePrefilter: true\n"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  perf_capture_prefilter: neutral"));
			Assert.That(switches, Does.Contain("\n  perf_capture_prefilter:  "));
			Assert.That(switches, Does.Contain("    EngineerBotModule:\n      PerfCapturePrefilter: true"));
		}
	}
}
