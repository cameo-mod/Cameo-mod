#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-BB-01 Lane A (row perf_bb_sweep_memo). Benchmark log 20261210-132102: 137 BaseBuilder calls of 5 ms or more after tick 10, most on a READY building's
	// placement visit, where the gap buffer and the advisor's legal-cell list were rebuilt for every search of the same sweep. The memo builds each once per sweep
	// and key. These tests hold the Leader's condition: the memoised path returns IDENTICAL sets, lists and chosen cells on the same synthetic base.
	[TestFixture]
	public sealed class PerfBb01Test
	{
		const int MinRadius = 2;
		const int MaxRadius = 20;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		// A synthetic base: 3x2 footprints scattered around the centre. The array plays the part of playerBuildings (one array per sweep).
		static CPos[][] Base(int seed, int buildings)
		{
			var rng = new Random(seed);
			return Enumerable.Range(0, buildings).Select(_ =>
			{
				var at = new CPos(100 + rng.Next(-18, 19), 100 + rng.Next(-18, 19));
				return new[] { at, at + new CVec(1, 0), at + new CVec(2, 0), at + new CVec(0, 1), at + new CVec(1, 1), at + new CVec(2, 1) };
			}).ToArray();
		}

		// The unmemoised path, as the queue manager runs it with the row off: the buffer from the footprints, then the annulus filtered by a 2x2 footprint against it.
		static HashSet<CPos> PlainBuffer(CPos[][] own, int gap) => BuildingGapRule.BufferCells(own.SelectMany(f => f), gap);

		static List<CPos> PlainLegal(CPos center, HashSet<CPos> buffer)
		{
			var legal = new List<CPos>();
			for (var y = -MaxRadius; y <= MaxRadius; y++)
				for (var x = -MaxRadius; x <= MaxRadius; x++)
				{
					var d = x * x + y * y;
					if (d < MinRadius * MinRadius || d > MaxRadius * MaxRadius)
						continue;

					var cell = center + new CVec(x, y);
					if (buffer.Contains(cell) || buffer.Contains(cell + new CVec(1, 0)) || buffer.Contains(cell + new CVec(0, 1)) || buffer.Contains(cell + new CVec(1, 1)))
						continue;

					legal.Add(cell);
				}

			return legal;
		}

		// A stand-in for the advisor's pick: the legal cell nearest the centre, first in list order on a tie.
		static CPos? Pick(List<CPos> legal, CPos center) => legal.Count == 0 ? null : legal.OrderBy(c => (c - center).LengthSquared).First();

		[Test]
		public void AdvisorAdjacencyKeepsNativeFootprintShapeAndClippedBounds()
		{
			var origin = new CPos(10, 10);
			var start = new CPos(9, 9);
			var end = new CPos(14, 14);
			var footprint = new[] { new CVec(0, 0), new CVec(2, 1) };
			bool Admits(CPos provider, bool circular) => BaseBuilderQueueEvalCA.AdvisorProviderWithin(
				origin, start, end, footprint, 1, circular, cell => cell == provider);

			Assert.That(Admits(new CPos(9, 9), false), Is.True, "square adjacency includes the corner");
			Assert.That(Admits(new CPos(9, 9), true), Is.False, "circular adjacency excludes the corner");
			Assert.That(Admits(new CPos(13, 11), true), Is.True, "a non-origin footprint tile can reach the provider");
			Assert.That(Admits(new CPos(14, 11), false), Is.False, "the native end bound is exclusive");
			Assert.That(Admits(new CPos(8, 10), false), Is.False, "the native scan begins at the clipped start");
		}

		[Test]
		public void TheMemoisedSweepReturnsTheSameBufferListAndChosenCellAsThePlainPath()
		{
			for (var seed = 1; seed <= 20; seed++)
			{
				var own = Base(seed, 10 + seed * 3);
				var memo = new PlacementSweepMemo();
				var actor = new object();
				var producer = new object();
				foreach (var gap in new[] { 1, 2, 3 })
				{
					foreach (var center in new[] { new CPos(100, 100), new CPos(108, 95) })
					{
						var plainLegal = PlainLegal(center, PlainBuffer(own, gap));
						var plainPick = Pick(plainLegal, center);

						// Three asks in one tick, as the place-anywhere bypass does.
						for (var ask = 0; ask < 3; ask++)
						{
							var buffer = memo.Buffer(own, gap, () => PlainBuffer(own, gap));
							Assert.That(buffer.SetEquals(PlainBuffer(own, gap)), Is.True, $"seed {seed} gap {gap}: the buffer");
							var legal = memo.Legal(500, own, actor, true, producer, center, gap, () => PlainLegal(center, memo.Buffer(own, gap, () => PlainBuffer(own, gap))));
							Assert.That(legal, Is.EqualTo(plainLegal), $"seed {seed} gap {gap} ask {ask}: the legal cells, in order");
							Assert.That(Pick(legal, center), Is.EqualTo(plainPick), $"seed {seed} gap {gap} ask {ask}: the chosen cell");
						}
					}
				}

				Assert.That(memo.BufferBuilds, Is.EqualTo(3), "one buffer per gap");
				Assert.That(memo.LegalBuilds, Is.EqualTo(6), "one list per (gap, centre)");
				Assert.That(memo.LegalHits, Is.EqualTo(12), "the second and third ask reuse it");
			}
		}

		[Test]
		public void ANewSweepANewTickOrAnyOtherKeyPartRebuilds()
		{
			var own = Base(7, 30);
			var memo = new PlacementSweepMemo();
			var (actor, producer, center) = (new object(), new object(), new CPos(100, 100));
			var builds = 0;
			List<CPos> Ask(int tick, object sweep, object a, bool near, object p, CPos c, int gap) =>
				memo.Legal(tick, sweep, a, near, p, c, gap, () => { builds++; return PlainLegal(c, PlainBuffer(own, gap)); });

			Ask(10, own, actor, true, producer, center, 1);
			Ask(10, own, actor, true, producer, center, 1);
			Assert.That(builds, Is.EqualTo(1), "same key, same tick: reused");

			Ask(10, own, new object(), true, producer, center, 1);
			Ask(10, own, actor, false, producer, center, 1);
			Ask(10, own, actor, true, new object(), center, 1);
			Ask(10, own, actor, true, producer, center + new CVec(1, 0), 1);
			Ask(10, own, actor, true, producer, center, 2);
			Assert.That(builds, Is.EqualTo(6), "another actor type, flag, producer, centre or gap is another list");

			Ask(11, own, actor, true, producer, center, 1);
			Assert.That(builds, Is.EqualTo(7), "a new tick rebuilds: the world may have changed");
			Ask(11, (CPos[][])own.Clone(), actor, true, producer, center, 1);
			Assert.That(builds, Is.EqualTo(8), "a new building array (a new sweep) rebuilds, equal content or not");

			var bufferBuilds = 0;
			HashSet<CPos> Buffer(object sweep, int gap) => memo.Buffer(sweep, gap, () => { bufferBuilds++; return PlainBuffer(own, gap); });
			Assert.That(Buffer(own, 1), Is.SameAs(Buffer(own, 1)));
			Buffer(own, 2);
			Buffer(own.Clone(), 1);
			Assert.That(bufferBuilds, Is.EqualTo(3), "one per gap, and again for a new array");
		}

		[Test]
		public void EveryCallerGetsItsOwnListSoACallerCannotChangeTheNextAnswer()
		{
			var own = Base(3, 25);
			var memo = new PlacementSweepMemo();
			var (actor, producer, center) = (new object(), new object(), new CPos(100, 100));
			List<CPos> Ask() => memo.Legal(1, own, actor, true, producer, center, 1, () => PlainLegal(center, PlainBuffer(own, 1)));

			var first = Ask();
			var expected = first.ToList();
			first.Clear();
			var second = Ask();
			second.Reverse();
			Assert.That(Ask(), Is.EqualTo(expected));
			Assert.That(memo.LegalBuilds, Is.EqualTo(1));
		}

		// Before/after numbers for the commit message. Prints only (a timing assert would flake on a loaded machine).
		[Test]
		public void Benchmark()
		{
			var own = Base(11, 80);
			var center = new CPos(100, 100);
			var (actor, producer) = (new object(), new object());
			const int Visits = 200;

			var plain = Stopwatch.StartNew();
			for (var v = 0; v < Visits; v++)
				for (var ask = 0; ask < 3; ask++)
					Pick(PlainLegal(center, PlainBuffer(own, 2)), center);
			plain.Stop();

			var memoised = Stopwatch.StartNew();
			for (var v = 0; v < Visits; v++)
			{
				var sweep = (CPos[][])own.Clone(); // a new sweep per visit
				var memo = new PlacementSweepMemo();
				for (var ask = 0; ask < 3; ask++)
					Pick(memo.Legal(v, sweep, actor, true, producer, center, 2, () => PlainLegal(center, memo.Buffer(sweep, 2, () => PlainBuffer(own, 2)))), center);
			}

			memoised.Stop();
			TestContext.Out.WriteLine($"PERF-BB-01 Lane A, 80 buildings, 3 asks per visit, {Visits} visits: plain {plain.Elapsed.TotalMilliseconds / Visits:F3} ms per visit, memo {memoised.Elapsed.TotalMilliseconds / Visits:F3} ms per visit");
		}

		[Test]
		public void TheQueueManagerReadsThroughTheMemoOnlyWithTheRowOnAndTheRowIsRegistered()
		{
			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool PerfSweepMemo = false;"), "off in code");
			Assert.That(module, Does.Contain("public bool PerfSweepMemoArmed => Info.PerfSweepMemo && switchesActive;"));

			var q = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(q, Does.Contain("if (baseBuilder.PerfSweepMemoArmed)\n\t\t\t\treturn sweepMemo.Buffer(playerBuildings, gap, () => BuildOwnBuildingBufferCells(gap));\n\n\t\t\treturn BuildOwnBuildingBufferCells(gap);"),
				"row off = the plain build");
			Assert.That(q, Does.Contain("if (baseBuilder.PerfSweepMemoArmed && playerBuildings != null)\n\t\t\t\treturn sweepMemo.Legal(world.WorldTick, playerBuildings, actorInfo, distanceToBaseIsImportant, producer, baseCenter, gap,\n" +
				"\t\t\t\t\t() => BuildAdvisorLegalCells(actorInfo, bi, distanceToBaseIsImportant, producer, baseCenter, gap));\n\n\t\t\treturn BuildAdvisorLegalCells(actorInfo, bi, distanceToBaseIsImportant, producer, baseCenter, gap);"),
				"the key carries every input of the build; row off = the plain build");
			Assert.That(Regex.Matches(q, @"playerBuildings = world\.ActorsHavingTrait<Building>\(\)\.Where\(a => a\.Owner == player\)\.ToArray\(\);").Count, Is.EqualTo(2),
				"the list is a new array at each refresh and is assigned nowhere else, so its reference is the sweep");
			Assert.That(Regex.Matches(q, @"ownBuildingBuffer\.(?!Contains[()])").Count, Is.EqualTo(0), "every caller only reads the shared set");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(yaml, "PerfSweepMemo:").Count, Is.EqualTo(1), "genericbot only");
			// The memo row follows PlaceAnywhereFullDomain in the same trait block (later reviewed rows, e.g. CRAWL-POWER-01, may sit between; no trait header may).
			var fullDomain = yaml.IndexOf("\n\t\tPlaceAnywhereFullDomain: true\n", StringComparison.Ordinal);
			var memoRow = yaml.IndexOf("\n\t\t# PERF-BB-01 Lane A (row perf_bb_sweep_memo)", fullDomain + 1, StringComparison.Ordinal);
			Assert.That(fullDomain, Is.GreaterThan(0));
			Assert.That(memoRow, Is.GreaterThan(fullDomain));
			Assert.That(Regex.IsMatch(yaml.Substring(fullDomain, memoRow - fullDomain + 1), "\n\t[^\t]"), Is.False, "same BaseBuilder block");
			Assert.That(yaml, Does.Contain("\n\t\tPerfSweepMemo: true\n"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  perf_bb_sweep_memo: neutral"));
			Assert.That(switches, Does.Contain("\n  perf_bb_sweep_memo:  "));
			Assert.That(switches, Does.Contain("    BaseBuilderBotModuleCA@generic:\n      PerfSweepMemo: true"));
		}
	}
}
