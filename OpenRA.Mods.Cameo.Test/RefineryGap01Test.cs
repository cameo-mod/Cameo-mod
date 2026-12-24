#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class RefineryGap01Test
	{
		const string Logic = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/";

		[TestCase(8656, 8717)]
		[TestCase(9757, 9818)]
		public void ReleaseDoesNotRestartTheOrderWindow(int ready, int lastOrder)
		{
			Assert.That(RefineryGapDeadlineCA.PreferenceLimit(75, false, 40), Is.EqualTo(75));
			Assert.That(RefineryGapDeadlineCA.PreferenceLimit(75, true, 40), Is.EqualTo(35));
			Assert.That(RefineryGapDeadlineCA.PreferenceLimit(25, true, 40), Is.EqualTo(25));
			Assert.That(RefineryGapDeadlineCA.OrderBy(ready, 14), Is.EqualTo(lastOrder));
			Assert.That(RefineryGapDeadlineCA.LastGapVisit(null, lastOrder, 2), Is.False);
			Assert.That(RefineryGapDeadlineCA.LastGapVisit(lastOrder, lastOrder - 2, 2), Is.False);
			Assert.That(RefineryGapDeadlineCA.LastGapVisit(lastOrder, lastOrder - 1, 2), Is.True);
			Assert.That(RefineryGapDeadlineCA.LastGapVisit(lastOrder, lastOrder, 1), Is.True);
		}

		[Test]
		public void EarlyPlacementKeepsOriginalRefundClock()
		{
			const int original = 1000 + 75;
			Assert.That(RefineryGapDeadlineCA.RefundDue(original, 1040, true, true), Is.False);
			Assert.That(RefineryGapDeadlineCA.RefundDue(original, 1149, true, true), Is.False);
			Assert.That(RefineryGapDeadlineCA.RefundDue(original, 1150, true, true), Is.True);
			Assert.That(RefineryGapDeadlineCA.RefundDue(original, 1324, false, true), Is.False);
			Assert.That(RefineryGapDeadlineCA.RefundDue(original, 1325, false, true), Is.True);
			Assert.That(RefineryGapDeadlineCA.RefundDue(original, original, true, false), Is.True);
		}

		static string Read(string relative)
		{
			var root = new DirectoryInfo(AppContext.BaseDirectory);
			while (root != null && !File.Exists(Path.Combine(root.FullName, "mod.config")))
				root = root.Parent;

			Assert.That(root, Is.Not.Null);
			return File.ReadAllText(Path.Combine(root.FullName, relative)).Replace("\r\n", "\n");
		}

		// The field is one cell; the gap is the distance in cells, as RefineryResourceGap measures it (it changes by at most one per cell).
		static Func<CPos, int> GapTo(int x, int y) => c => Math.Max(Math.Abs(c.X - x), Math.Abs(c.Y - y));

		static (RefineryGapSearch Search, RefineryGapSearch.Outcome Outcome, int Visits) Run(PlaceAnywhereCA.Rect[] rects, int budget,
			Func<CPos, int> gap, Func<CPos, bool> legal, Func<CPos, int> tier)
		{
			var search = new RefineryGapSearch(rects);
			for (var visits = 1; visits < 100000; visits++)
			{
				var outcome = search.Step(budget, gap, legal, tier);
				if (outcome != RefineryGapSearch.Outcome.Running)
					return (search, outcome, visits);
			}

			Assert.Fail("the search never ended");
			return default;
		}

		[Test]
		public void AServingSiteWinsOverAnEarlierLegalSiteFarFromTheField()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(0, 0, 8, 8), new PlaceAnywhereCA.Rect(20, 0, 8, 8) };
			var gap = GapTo(27, 4);
			var (search, outcome, _) = Run(rects, 32, gap, _ => true, _ => 0);
			Assert.That(PlaceAnywhereCA.Scan(rects, default, 32, null, _ => true).Found, Is.EqualTo(new CPos(0, 0)), "the old search took the first legal cell");
			Assert.That(outcome, Is.EqualTo(RefineryGapSearch.Outcome.Site));
			Assert.That(search.BestGap, Is.InRange(0, 2));
			Assert.That(RefinerySiteSearchLogic.AdmitSample(gap(search.Best.Value)), Is.True);
		}

		[Test]
		public void WithNoServingSiteTheSmallestGapWinsAndOnlyAnEmptyAreaGivesNone()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(0, 0, 10, 6) };
			var (search, outcome, _) = Run(rects, 32, GapTo(30, 3), c => c.X < 7, _ => 0);
			Assert.That(outcome, Is.EqualTo(RefineryGapSearch.Outcome.Site), "never a refusal");
			Assert.That(search.Best.Value.X, Is.EqualTo(6));
			Assert.That(search.BestGap, Is.EqualTo(24));

			Assert.That(Run(rects, 32, GapTo(30, 3), _ => false, _ => 0).Outcome, Is.EqualTo(RefineryGapSearch.Outcome.None));
			Assert.That(Run(rects, 32, _ => int.MaxValue, _ => true, _ => 0).Outcome, Is.EqualTo(RefineryGapSearch.Outcome.None), "no field known: the whole-area search decides");
			Assert.That(Run([], 32, GapTo(0, 0), _ => true, _ => 0).Outcome, Is.EqualTo(RefineryGapSearch.Outcome.None));
		}

		[Test]
		public void AServingSiteAtFullSpacingComesBeforeACloserOneAtALowerTier()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(0, 0, 12, 1) };
			var (search, _, _) = Run(rects, 32, GapTo(5, 0), _ => true, c => c.X >= 7 ? 0 : 2);
			Assert.That(search.Best, Is.EqualTo((CPos?)new CPos(7, 0)));

			// Every admitted key is better than every other gap, whatever the tier.
			Assert.That(RefineryGapSearch.Key(2, 2), Is.LessThan(RefineryGapSearch.Key(3, 0)));
			Assert.That(RefineryGapSearch.Key(int.MaxValue, 0), Is.EqualTo(int.MaxValue));
		}

		[Test]
		public void SkippedCellsNeverHideABetterSiteAndTheVisitSizeDoesNotChangeTheAnswer()
		{
			for (var seed = 0; seed < 300; seed++)
			{
				var rng = new Random(seed);
				var rects = new PlaceAnywhereCA.Rect[rng.Next(1, 5)];
				for (var i = 0; i < rects.Length; i++)
					rects[i] = new PlaceAnywhereCA.Rect(rng.Next(0, 30), rng.Next(0, 30), rng.Next(1, 13), rng.Next(1, 13));

				var gap = GapTo(rng.Next(0, 45), rng.Next(0, 45));
				var legalShare = rng.Next(1, 100);
				bool Legal(CPos c) => (c.X * 7919 + c.Y * 104729 + seed * 31) % 100 < legalShare;
				int Tier(CPos c) => (c.X * 13 + c.Y * 17 + seed) % 3;

				var best = int.MaxValue;
				var cells = 0;
				foreach (var r in rects)
					for (var y = r.Y; y < r.Y + r.H; y++)
						for (var x = r.X; x < r.X + r.W; x++)
						{
							cells++;
							var c = new CPos(x, y);
							if (Legal(c))
								best = Math.Min(best, RefineryGapSearch.Key(gap(c), Tier(c)));
						}

				var (whole, outcome, _) = Run(rects, int.MaxValue, gap, Legal, Tier);
				var (sliced, slicedOutcome, visits) = Run(rects, 5, gap, Legal, Tier);
				Assert.That(slicedOutcome, Is.EqualTo(outcome), $"seed {seed}");
				Assert.That(sliced.Best, Is.EqualTo(whole.Best), $"seed {seed}");
				Assert.That(visits, Is.LessThanOrEqualTo((cells + rects.Length) / 5 + 1), $"seed {seed}: at most one unit per cell and rectangle");
				if (best == int.MaxValue)
				{
					Assert.That(outcome, Is.EqualTo(RefineryGapSearch.Outcome.None), $"seed {seed}");
					continue;
				}

				Assert.That(outcome, Is.EqualTo(RefineryGapSearch.Outcome.Site), $"seed {seed}");
				var key = RefineryGapSearch.Key(whole.BestGap, Tier(whole.Best.Value));
				if (best < 3)
					Assert.That(key, Is.LessThan(3), $"seed {seed}: a serving site at full spacing ends the search");
				else
					Assert.That(key, Is.EqualTo(best), $"seed {seed}");
			}
		}

		[Test]
		public void TheReleasedPathRunsGapBeforeFallbackAndHonorsBothDeadlines()
		{
			var s = Read(Logic + "BaseBuilderQueueManagerCA.PlaceAnywhere01.cs");
			var guard = s.IndexOf("if (!deadlineGapOn && (paStepTick == world.WorldTick || DeferPlaceAnywhereStep(queue)))", StringComparison.Ordinal);
			Assert.That(s, Does.Contain("var deadlineGapOn = gapOn && RefineryGapDeadlineOn;"));
			var ranked = s.IndexOf("if (candidate is CPos ranked && (ServedOnRelease(item, ranked) || !gapOn && !fallbackOn))", StringComparison.Ordinal);
			var near = s.IndexOf("var near = RefineryGapStep(queue, item, actorInfo);", StringComparison.Ordinal);
			var whole = s.IndexOf("var step = fallbackOn", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThan(0));
			Assert.That(ranked, Is.GreaterThan(guard));
			Assert.That(near, Is.GreaterThan(ranked));
			Assert.That(whole, Is.GreaterThan(near));
			Assert.That(s.Substring(near, whole - near), Does.Contain("KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);\n\t\t\t\treturn false;"));
			Assert.That(s, Does.Contain("budgetMultiplier: RefineryGapDeadlineCA.WholeAreaBudgetMultiplier"));

			var gap = Read(Logic + "BaseBuilderQueueManagerCA.RefineryGap01.cs");
			Assert.That(gap, Does.Contain("var budget = CrawlGrant();"), "the cell budget of the gap search");
			Assert.That(gap, Does.Contain("NotePlaceAnywhereStep();"), "it takes the one step of the tick");
			Assert.That(gap, Does.Contain("pass.Spent = true;"), "the old off path stays unchanged");
			Assert.That(gap, Does.Contain("pass.ReleasedTick = now;"));
			Assert.That(gap, Does.Contain("RefineryGapDeadlineCA.Reached(pass.ReleasedTick, now)"));

			var search = Read(Logic + "RefineryGapSearch.cs");
			Assert.That(search, Does.Contain("(int)(byFloor[next] >> 32) > Reach(bestKey)"),
				"rectangles whose lower bound is outside every field's useful reach are skipped in sorted order");
		}

		[Test]
		public void DeadlineRowIsDefaultOffAndArmedOnlyInTheGenericOverlay()
		{
			var module = Read("OpenRA.Mods.CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool RefineryGapDeadline = false;"));
			Assert.That(module, Does.Contain("public bool RefineryGapDeadlineArmed => Info.RefineryGapDeadline && switchesActive;"));

			var ai = Read("mods/cameo/ai/ai.yaml");
			Assert.That(ai, Does.Contain("RefineryGapDeadline: true"));
			var switches = Read("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("refinery_gap_deadline_01: []"));
			Assert.That(switches, Does.Contain("refinery_gap_deadline_01: restraint"));
			Assert.That(switches, Does.Contain("BaseBuilderBotModuleCA@generic:\n      RefineryGapDeadline: true"));
		}

		[Test]
		public void SixtyProvidersWithOnlyTheLastLegalCellArePlacedWithoutCancellation()
		{
			var rects = new PlaceAnywhereCA.Rect[60];
			for (var i = 0; i < rects.Length; i++)
				rects[i] = new PlaceAnywhereCA.Rect(i, 0, 1, 1);

			var search = new RefineryGapSearch(rects);
			var outcome = search.Step(32 * RefineryGapDeadlineCA.WholeAreaBudgetMultiplier,
				RefineryGapDeadlineCA.MaxSkippedPerVisit, _ => 5, cell => cell.X == 59, _ => 0);
			Assert.That(outcome, Is.EqualTo(RefineryGapSearch.Outcome.Site));
			Assert.That(search.Best, Is.EqualTo((CPos?)new CPos(59, 0)));
			Assert.That(RefineryGapDeadlineCA.CancelWholeArea(100, 150, false, true), Is.False);
		}

		[Test]
		public void WholeAreaCancelsWhenCompleteOrAtTheReleaseLimit()
		{
			Assert.That(RefineryGapDeadlineCA.Reached(100, 174), Is.False);
			Assert.That(RefineryGapDeadlineCA.Reached(100, 175), Is.True);
			Assert.That(RefineryGapDeadlineCA.CancelWholeArea(100, 149, true, false), Is.True);
			Assert.That(RefineryGapDeadlineCA.CancelWholeArea(100, 349, false, false), Is.False);
			Assert.That(RefineryGapDeadlineCA.CancelWholeArea(100, 350, false, false), Is.True);
			Assert.That(RefineryGapDeadlineCA.HardTimeout(100, 350, false), Is.True);
			Assert.That(RefineryGapDeadlineCA.HardTimeout(100, 350, true), Is.False, "a completed no-site pass receives the normal ban");
		}

		[Test]
		public void TheVerdictRowIsDevOnlyAndWrittenOnAChange()
		{
			var s = Read(Logic + "BaseBuilderQueueManagerCA.RefineryVerdict01.cs");
			foreach (var name in new[] { "RefineryVerdictFor(Actor producer)", "RefineryVerdictPick(bool plantFirst)", "RefineryVerdictTier(RefineryFieldGateCA.EconomyVerdict verdict)" })
				Assert.That(s, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid " + name));

			Assert.That(s, Does.Contain("out var last) && last == verdict)\n\t\t\t\treturn;"), "one row per change");
			Assert.That(s, Does.Not.Contain(".Off("), "the logger reads no switch");

			var want = Read(Logic + "BaseBuilderQueueManagerCA.RefineryWant.cs");
			var row = want.IndexOf("RefineryVerdictRow(gate, picked);", StringComparison.Ordinal);
			Assert.That(row, Is.GreaterThan(0));
			Assert.That(row, Is.LessThan(want.IndexOf("if (now - refineryWantLogged < 750", StringComparison.Ordinal)), "before the spacing of the stream line");

			var observer = Read("OpenRA.Mods.Cameo/Traits/BotModules/BuildQueueDecisionObserver.cs");
			Assert.That(observer, Does.Contain("line.Int(\"resource_gap\", proof.Gap);"));
			Assert.That(observer, Does.Contain("proof.GapPhase ?? proof.Phase ?? proof.Source"));
		}
	}
}
