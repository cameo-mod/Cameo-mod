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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	// REF2-LATE-01 fix C (row coverage_far_fields_01): when the coverage model re-opens, a field with no own refinery inside the serve radius gets its answer at once.
	// The answer is the one the sweep gives today; no search is added, moved or dropped.
	[TestFixture]
	public sealed class CoverageFarFields01Test
	{
		const int Serve = 10;
		const byte Unknown = (byte)RefineryCoverageVerdict.Unknown;
		const byte Unserved = (byte)RefineryCoverageVerdict.Unserved;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static int Count(string text, string part) => text.Split(new[] { part }, StringSplitOptions.None).Length - 1;

		// The planner's re-open block and EvaluateCoverageTick without a world: the real budget, patch walk, radius test and aggregation, with a table instead of the pathfinder.
		// One dock and one harvester type per refinery. TheModelStillMatchesThePlanner pins the lines this copies.
		sealed class Sweep
		{
			public readonly List<(int Refinery, CPos Anchor, int Cell, bool Outbound)> Searches = new();
			public byte[] Verdicts = Array.Empty<byte>();
			public RefineryProbeBudget Budget;
			public int Cursor;
			public int Pending;
			public int Scanned;
			public int FirstDeferred = -1;
			public int Completed;

			readonly bool farFields;
			readonly IReadOnlyList<CPos> anchors;
			readonly int[] fieldCells;
			readonly Func<int, CPos, int, bool, bool> open;
			readonly List<CPos> refineries = new();
			readonly HashSet<(int Refinery, CPos Anchor, int Cell, bool Outbound)> known = new();
			readonly Dictionary<(int Anchor, int Refinery), int> progress = new();
			readonly HashSet<(int Anchor, int Refinery)> evaluated = new();

			public Sweep(bool farFields, IReadOnlyList<CPos> anchors, int[] fieldCells, Func<int, CPos, int, bool, bool> open)
			{
				this.farFields = farFields;
				this.anchors = anchors;
				this.fieldCells = fieldCells;
				this.open = open;
			}

			static RefineryProbeBudget NewBudget() => new(32, 64, 1);

			public void Reopen(IEnumerable<CPos> standing, bool keepRoutes)
			{
				refineries.Clear();
				refineries.AddRange(standing);
				if (!keepRoutes)
					known.Clear();

				Verdicts = new byte[anchors.Count];
				progress.Clear();
				evaluated.Clear();
				Cursor = 0;
				Pending = anchors.Count;
				Scanned = 0;
				FirstDeferred = -1;
				Budget = NewBudget();
				if (farFields && refineries.Count > 0)
					RefineryCoverageOracle.AnswerFarAnchors(Verdicts, anchors, refineries, Serve);
			}

			bool? Search(int r, int a, int cell, bool outbound)
			{
				var key = (r, anchors[a], cell, outbound);
				if (!known.Contains(key))
				{
					if (!Budget.TryConsumeProbe())
						return null;

					known.Add(key);
					Searches.Add(key);
				}

				return open(r, anchors[a], cell, outbound);
			}

			public void Visit()
			{
				if (Pending == 0 && FirstDeferred < 0 && Budget.TickProbeLimit > 0)
				{
					Budget.NewTick();
					Cursor += anchors.Count;
					Scanned += anchors.Count;
					return;
				}

				Budget.NewTick();
				var n = anchors.Count;
				var scanned = 0;
				var rearm = false;
				while (scanned < n && Budget.TickProbesOpen)
				{
					var a = Cursor % n;
					Cursor++;
					scanned++;
					Scanned++;
					if (Cursor % n == 0 && FirstDeferred >= 0)
						rearm = true;
					if (Verdicts[a] != Unknown)
						continue;

					var anyCovered = false;
					var anyDeferred = false;
					var tickCapHit = false;
					for (var r = 0; r < refineries.Count; r++)
					{
						if (!RefineryCoverageOracle.WithinServeRadius(anchors[a], refineries[r], Serve))
							continue;

						if (!evaluated.Contains((a, r)))
						{
							if (!Budget.TryConsumeSite())
							{
								anyDeferred = true;
								if (FirstDeferred < 0)
									FirstDeferred = a;

								break;
							}

							evaluated.Add((a, r));
						}

						var pairCovered = false;
						var walk = new PatchWalk(progress.TryGetValue((a, r), out var index) ? index : 0, fieldCells[a], 4);
						while (walk.HasCell && !pairCovered && !tickCapHit && !Budget.ProbeCapSpent)
						{
							var outbound = Search(r, a, walk.Index, true);
							var inbound = outbound == null ? null : Search(r, a, walk.Index, false);
							if (outbound == null || inbound == null)
							{
								anyDeferred = true;
								if (!Budget.ProbeCapSpent)
									tickCapHit = true;
								else if (FirstDeferred < 0)
									FirstDeferred = a;

								break;
							}

							pairCovered = outbound.Value && inbound.Value;
							walk.CompleteCell();
						}

						progress[(a, r)] = walk.Index;
						if (RefineryCoverageOracle.PairDeferredAfterWalk(pairCovered, walk, fieldCells[a]))
						{
							anyDeferred = true;
							if (Budget.ProbeCapSpent && FirstDeferred < 0)
								FirstDeferred = a;
						}

						anyCovered |= pairCovered;
						if (tickCapHit)
							break;
					}

					Verdicts[a] = (byte)RefineryCoverageOracle.Aggregate(anyCovered, anyDeferred);
					if (tickCapHit)
					{
						Cursor--;
						break;
					}
				}

				if (rearm)
				{
					Budget = NewBudget();
					evaluated.Clear();
					FirstDeferred = -1;
				}

				var hadPending = Pending;
				Pending = Verdicts.Count(v => v == Unknown);
				if (Pending == 0 && hadPending > 0)
					Completed++;
			}
		}

		static List<CPos> RandomAnchors(MersenneTwister random, int count) =>
			Enumerable.Range(0, count).Select(_ => new CPos(random.Next(0, 120), random.Next(0, 120))).Distinct().ToList();

		static bool Far(CPos anchor, List<CPos> refineries) =>
			refineries.All(r => !RefineryCoverageOracle.WithinServeRadius(anchor, r, Serve));

		[Test]
		public void EveryVisitSearchesTheSameAndEveryAnswerIsTheSameOnlyEarlier()
		{
			var earlier = 0;
			var searched = 0;
			for (var seed = 1; seed <= 60; seed++)
			{
				var random = new MersenneTwister(seed);
				var anchors = RandomAnchors(random, 40);
				var fieldCells = anchors.Select(_ => random.Next(1, 40)).ToArray();

				// One field in three has a way in and out; which of its cells opens it depends on the seed.
				bool Open(int refinery, CPos anchor, int cell, bool outbound) =>
					(anchor.X + anchor.Y + refinery + seed) % 3 == 0 && cell >= (anchor.X + seed) % 12;

				var before = new Sweep(false, anchors, fieldCells, Open);
				var after = new Sweep(true, anchors, fieldCells, Open);
				var refineries = new List<CPos>();
				before.Reopen(refineries, true);
				after.Reopen(refineries, true);

				// Buildings come at visits 5, 60, 130, 150 and 400: some while the check is still running, each with or without a new refinery.
				for (var visit = 0; visit < 3000; visit++)
				{
					if (visit is 5 or 60 or 130 or 150 or 400)
					{
						if (visit != 130)
						{
							var beside = anchors[random.Next(anchors.Count)];
							refineries.Add(new CPos(beside.X + random.Next(-6, 7), beside.Y + random.Next(-6, 7)));
						}

						var keepRoutes = random.Next(2) == 0;
						Assert.That(after.Completed, Is.GreaterThanOrEqualTo(before.Completed), "the end of a check is never lost");
						before.Reopen(refineries, keepRoutes);
						after.Reopen(refineries, keepRoutes);
					}

					before.Visit();
					after.Visit();

					// Plain comparisons: this runs for every visit of every seed.
					if (after.Searches.Count != before.Searches.Count || after.Cursor != before.Cursor || after.Scanned != before.Scanned
						|| after.FirstDeferred != before.FirstDeferred || after.Budget.ProbesUsed != before.Budget.ProbesUsed
						|| after.Budget.SitesEvaluated != before.Budget.SitesEvaluated || after.Pending > before.Pending)
						Assert.Fail($"seed {seed} visit {visit}: the visit searched or counted differently");

					for (var a = 0; a < anchors.Count; a++)
					{
						if (after.Verdicts[a] == before.Verdicts[a])
							continue;

						earlier++;
						if (before.Verdicts[a] != Unknown || after.Verdicts[a] != Unserved || !Far(anchors[a], refineries))
							Assert.Fail($"seed {seed} visit {visit} anchor {a}: {before.Verdicts[a]} became {after.Verdicts[a]}");
					}
				}

				Assert.That(after.Searches, Is.EqualTo(before.Searches), $"seed {seed}: the same searches in the same order");
				Assert.That(before.Pending, Is.Zero, $"seed {seed}: the old check finished");
				Assert.That(after.Verdicts, Is.EqualTo(before.Verdicts), $"seed {seed}: the same answers at the end");
				searched += before.Searches.Count;
			}

			Assert.That(searched, Is.GreaterThan(1000), "the seeds do search");
			Assert.That(earlier, Is.GreaterThan(1000), "the answers do come earlier");
		}

		[Test]
		public void OneHardFieldNoLongerHidesTheFieldsBehindIt()
		{
			// The game: the first refinery stands next to field 0, whose 30 cells have no way in; fields 1 to 4 are far away and free.
			var anchors = new List<CPos> { new(20, 20), new(60, 20), new(20, 60), new(60, 60), new(90, 90) };
			var fieldCells = new[] { 30, 30, 30, 30, 30 };
			var refinery = new[] { new CPos(24, 20) };
			var before = new Sweep(false, anchors, fieldCells, (_, _, _, _) => false);
			var after = new Sweep(true, anchors, fieldCells, (_, _, _, _) => false);
			before.Reopen(refinery, true);
			after.Reopen(refinery, true);
			before.Visit();
			after.Visit();
			Assert.That(before.Verdicts, Is.EqualTo(new byte[] { Unknown, Unknown, Unknown, Unknown, Unknown }), "today every field waits");
			Assert.That(after.Verdicts, Is.EqualTo(new byte[] { Unknown, Unserved, Unserved, Unserved, Unserved }), "only the field next to the refinery waits");
		}

		[Test]
		public void WithNoRefineryTheSweepAnswersEveryFieldInTheSameVisitWithoutASearch()
		{
			var anchors = RandomAnchors(new MersenneTwister(7), 59);
			var sweep = new Sweep(false, anchors, anchors.Select(_ => 20).ToArray(), (_, _, _, _) => true);
			sweep.Reopen(Array.Empty<CPos>(), true);
			sweep.Visit();
			Assert.That(sweep.Verdicts, Is.All.EqualTo(Unserved));
			Assert.That(sweep.Searches, Is.Empty);
			Assert.That(sweep.Completed, Is.EqualTo(1));
		}

		[Test]
		public void TheRadiusIsInclusiveAndAKnownAnswerStays()
		{
			var anchors = new List<CPos> { new(10, 0), new(10, 1), new(6, 8), new(50, 50), new(51, 50) };
			var verdicts = new[] { Unknown, Unknown, Unknown, (byte)RefineryCoverageVerdict.Covered, Unknown };
			RefineryCoverageOracle.AnswerFarAnchors(verdicts, anchors, new List<CPos> { new(0, 0), new(100, 100) }, Serve);
			Assert.That(verdicts, Is.EqualTo(new[] { Unknown, Unserved, Unknown, (byte)RefineryCoverageVerdict.Covered, Unserved }));
		}

		[Test]
		public void TheModelStillMatchesThePlanner()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

			// One radius test, used by the sweep and (through AnswerFarAnchors) by the first answer.
			Assert.That(planner, Does.Contain(
				"\t\t\t\t\tif (!RefineryCoverageOracle.WithinServeRadius(anchors[a], lastRefineryCells[r], serve))\n\t\t\t\t\t\tcontinue;\n\n\t\t\t\t\t// Whole-refresh ceiling (R1)"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/RefineryCoverageOracle.cs"), Does.Contain("near = WithinServeRadius(anchors[a], refineries[r], serveRadiusCells);"));

			// The answer comes last in the reset, so the cursor, the budget and the pending count are what they were; the evaluation of the same visit counts again.
			Assert.That(planner, Does.Contain(
				"\t\t\t\tif (Info.CoverageFarFields && refineryCells.Count > 0)\n" +
				"\t\t\t\t\tRefineryCoverageOracle.AnswerFarAnchors(anchorCoverageVerdict, anchors, refineryCells, serve);\n\n\t\t\t\tCovDevReopened();"));
			Assert.That(Count(planner, "AnswerFarAnchors("), Is.EqualTo(1));
			Assert.That(planner, Does.Contain("\t\t\t\tcoveragePendingAnchors = anchors.Count;\n"));
			Assert.That(planner, Does.Contain("\t\t\tvar hadPending = coveragePendingAnchors;\n\t\t\tcoveragePendingAnchors = anchorCoverageVerdict.Count(v => v == (byte)RefineryCoverageVerdict.Unknown);"));

			// The lines the model copies.
			Assert.That(planner, Does.Contain("\t\t\t\tif (anchorCoverageVerdict[a] != (byte)RefineryCoverageVerdict.Unknown)\n\t\t\t\t\tcontinue;\n"));
			Assert.That(planner, Does.Contain("\t\t\t\tif (coverageCursor % n == 0 && coverageFirstBudgetDeferred >= 0)\n\t\t\t\t\trearmCoverageBudget = true;\n"));
			Assert.That(planner, Does.Contain(
				"\t\t\t\tanchorCoverageVerdict[a] = (byte)RefineryCoverageOracle.Aggregate(anyCovered, anyDeferred);\n\t\t\t\tif (tickCapHit)\n\t\t\t\t{\n\t\t\t\t\tcoverageCursor--;\n\t\t\t\t\tbreak;"));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedOnceWithItsRow()
		{
			Assert.That(new ExpansionPlannerBotModuleInfo().CoverageFarFields, Is.False);

			var ai = Source("packaging/ai.yaml");
			Assert.That(Count(ai, "\n\t\tCoverageFarFields: true\n"), Is.EqualTo(1), "one armed line");
			var start = ai.IndexOf("\n\tExpansionPlannerBotModule:\n", StringComparison.Ordinal);
			var armed = ai.IndexOf("\n\t\tCoverageFarFields: true\n", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			Assert.That(armed, Is.GreaterThan(start));
			Assert.That(Regex.IsMatch(ai.Substring(start + 1, armed - start), @"\n\t[A-Za-z]"), Is.False, "inside the planner block");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  coverage_far_fields_01: capability  #"));
			Assert.That(Regex.IsMatch(switches, @"\n  coverage_far_fields_01: +#[^\n]*\n    ExpansionPlannerBotModule:\n      CoverageFarFields: true\n"), Is.True, "the switch row");
		}
	}
}
