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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PLACE-ANYWHERE-01 (playtest 12-09): a READY building is placed at any legal cell of our buildable area; the front/back hold never vetoes (a Hold is no failure);
	// the saturation cancel needs a whole-area pass that ran to its end with no legal cell.
	[TestFixture]
	public sealed class PlaceAnywhere01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Queue() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");

		static string Anywhere() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PlaceAnywhere01.cs");

		[Test]
		public void ALegalCellAnywhereMeansNoCancel()
		{
			// The pass found a cell (complete or not): never a cancel.
			Assert.That(PlaceAnywhereCA.MayCancel(true, true, true, true), Is.False);
			Assert.That(PlaceAnywhereCA.MayCancel(true, true, false, true), Is.False);

			// A pass that only used up its budget is no proof.
			Assert.That(PlaceAnywhereCA.MayCancel(true, true, false, false), Is.False);

			// Only a finished pass with no legal cell may cancel.
			Assert.That(PlaceAnywhereCA.MayCancel(true, true, true, false), Is.True);

			// Row off or no search (plug, deferring refinery): the old gate stands.
			Assert.That(PlaceAnywhereCA.MayCancel(false, true, false, true), Is.True);
			Assert.That(PlaceAnywhereCA.MayCancel(true, false, false, false), Is.True);
		}

		[Test]
		public void TheScanFindsALegalCellFarFromTheFirstRectangle()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(0, 0, 4, 4), new PlaceAnywhereCA.Rect(100, 100, 3, 3) };
			var step = PlaceAnywhereCA.Scan(rects, default, 1000, new HashSet<CPos>(), c => c == new CPos(101, 102));
			Assert.That(step.Found, Is.EqualTo((CPos?)new CPos(101, 102)));
		}

		[Test]
		public void ABudgetedScanResumesAndOnlyAFullPassIsComplete()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(0, 0, 10, 10) };
			var seen = new HashSet<CPos>();
			var cursor = default(PlaceAnywhereCA.Cursor);
			var tested = 0;
			PlaceAnywhereCA.Step step;
			var visits = 0;
			do
			{
				step = PlaceAnywhereCA.Scan(rects, cursor, 30, seen, _ => false);
				tested += step.Tested;
				cursor = step.Next;
				visits++;
			}
			while (!step.Complete && visits < 20);

			Assert.That(step.Complete, Is.True);
			Assert.That(step.Found, Is.Null);
			Assert.That(tested, Is.EqualTo(100), "every cell exactly once across the visits");
			Assert.That(visits, Is.EqualTo(4), "30 + 30 + 30 + 10");
		}

		[Test]
		public void AResumedScanStillFindsTheLastCell()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(0, 0, 10, 10) };
			var seen = new HashSet<CPos>();
			var cursor = default(PlaceAnywhereCA.Cursor);
			CPos? found = null;
			for (var i = 0; i < 10 && found == null; i++)
			{
				var step = PlaceAnywhereCA.Scan(rects, cursor, 30, seen, c => c == new CPos(9, 9));
				found = step.Found;
				cursor = step.Next;
			}

			Assert.That(found, Is.EqualTo((CPos?)new CPos(9, 9)));
		}

		[Test]
		public void OverlappingRectanglesTestACellOnce()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(0, 0, 4, 4), new PlaceAnywhereCA.Rect(2, 2, 4, 4) };
			var calls = 0;
			var step = PlaceAnywhereCA.Scan(rects, default, 1000, new HashSet<CPos>(), _ => { calls++; return false; });
			Assert.That(step.Complete, Is.True);
			Assert.That(calls, Is.EqualTo(16 + 16 - 4));
		}

		sealed class PlacementBudgetKnobs(int factor) : IBotLearnedKnobs
		{
			public bool TryResolvePermille(string knob, out int permille)
			{
				Assert.That(knob, Is.EqualTo(PlaceAnywhereCA.CellBudgetKnob));
				permille = factor;
				return true;
			}
		}

		[TestCase(0, 8)]
		[TestCase(500, 16)]
		[TestCase(1000, 32)]
		[TestCase(5000, 64)]
		public void LearnedBudgetUsesTheBoundedRead(int factor, int expected)
		{
			Assert.That(PlaceAnywhereCA.ResolveCellBudget(null), Is.EqualTo(32));
			Assert.That(PlaceAnywhereCA.ResolveCellBudget(new PlacementBudgetKnobs(factor)), Is.EqualTo(expected));
		}

		[Test]
		public void DuplicatesSpendBudgetAndTheLaterLegalCellStillWins()
		{
			var rects = new[]
			{
				new PlaceAnywhereCA.Rect(0, 0, 3, 1),
				new PlaceAnywhereCA.Rect(0, 0, 3, 1),
				new PlaceAnywhereCA.Rect(3, 0, 2, 1)
			};
			var seen = new HashSet<CPos>();
			var reserved = new CPos(3, 0);
			var winner = new CPos(4, 0);
			bool Legal(CPos c) => c.X >= 3 && c != reserved;

			var first = PlaceAnywhereCA.Scan(rects, default, 3, seen, Legal);
			Assert.That(first.Tested, Is.EqualTo(3));
			Assert.That(first.Complete, Is.False);
			var overlap = PlaceAnywhereCA.Scan(rects, first.Next, 3, seen, Legal);
			Assert.That(overlap.Tested, Is.Zero);
			Assert.That(overlap.Complete, Is.False);
			var tail = PlaceAnywhereCA.Scan(rects, overlap.Next, 3, seen, Legal);
			Assert.That(tail.Found, Is.EqualTo(winner));
		}

		[Test]
		public void TheCandidateRectCoversEveryTopLeftThatTouchesTheProviderArea()
		{
			// Provider 3x3 at (10,10), building 2x2, adjacent 2: top-left X from 10-2-1 = 7 to 10+3-1+2 = 14.
			var r = PlaceAnywhereCA.CandidateRect(10, 10, 3, 3, 2, 2, 2);
			Assert.That((r.X, r.Y), Is.EqualTo((7, 7)));
			Assert.That(r.X + r.W - 1, Is.EqualTo(14));
			Assert.That(r.Y + r.H - 1, Is.EqualTo(14));
		}

		[Test]
		public void AFrontBackHoldIsBypassedAndNeverCountsAsAFailure()
		{
			var q = Queue();

			// The advisor's Hold returns null only while the bypass is off (both the building and the defence-demand paths).
			Assert.That(System.Text.RegularExpressions.Regex.Matches(q, @"if \(!bypassFrontBackHold\)\s*return \(null, null, 0\);").Count, Is.EqualTo(2));

			// TickQueue runs the same call again with the hold bypassed, before the hold check and before any failure is counted.
			var bypass = q.IndexOf("bypassFrontBackHold = true;", StringComparison.Ordinal);
			var holdCheck = q.IndexOf("if (frontBackHold && !(ReadyWatchdogOn", StringComparison.Ordinal);
			var failure = q.IndexOf("else if (++failCount >= baseBuilder.Info.MaximumFailedPlacementAttempts)", StringComparison.Ordinal);
			Assert.That(bypass, Is.GreaterThan(0));
			Assert.That(bypass, Is.LessThan(holdCheck));
			Assert.That(holdCheck, Is.LessThan(failure));
			Assert.That(q, Does.Contain("if (frontBackHold && PlaceAnywhereOn)"));
		}

		[Test]
		public void TheWholeAreaSearchRunsBeforeTheFailurePathAndTheCancelNeedsItsVerdict()
		{
			var q = Queue();
			var search = q.IndexOf("PlaceAnywhereSearch(currentBuilding, actorInfo, queue.Actor,\n\t\t\t\t\tobjectivePlan: objectivePlan, objectiveProvider: objectivePlacement ? objectiveProvider : null);", StringComparison.Ordinal);
			var failure = q.IndexOf("else if (++failCount >= baseBuilder.Info.MaximumFailedPlacementAttempts)", StringComparison.Ordinal);
			Assert.That(search, Is.GreaterThan(0));
			Assert.That(search, Is.LessThan(failure));
			Assert.That(q, Does.Contain("PlaceAnywhereCA.MayCancel(PlaceAnywhereOn, placeAnywhereRan, placeAnywhereComplete, placeAnywhereFound)"));

			// A spent budget returns false (READY kept, no failure budget); a found cell becomes the location.
			Assert.That(q, Does.Contain("PlaceAnywhereLog(\"search_continues\""));
			Assert.That(q, Does.Contain("location = anywhere.Cell;"));
			Assert.That(q, Does.Contain("PlaceAnywhereLog(\"cancel_unplaceable\""));
		}

		[Test]
		public void TheSearchUsesTheEnginesOwnLegalityAndNoRandomDraw()
		{
			var a = Anywhere();
			Assert.That(a, Does.Contain("world.CanPlaceBuilding(cell, actorInfo, bi, null)"));
			Assert.That(a, Does.Contain("bi.IsCloseEnoughToBase(world, player, actorInfo, producer, cell)"));
			Assert.That(a, Does.Not.Contain("BotRng"));
			Assert.That(a, Does.Contain("AblationIds.PlaceAnywhere01"));
		}

		[Test]
		public void TheRowIsArmedInTheAiYamlNextToLatchScope()
		{
			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("LatchScope: true"));
			Assert.That(yaml, Does.Contain("PlaceAnywhere: true"));
			Assert.That(AblationIds.PlaceAnywhere01, Is.EqualTo("place_anywhere_01"));
		}
	}
}
