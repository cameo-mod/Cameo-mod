#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-HOLD-01 (row crawl_hold_01, game 3 trace): a blocked crawl search keeps the READY building, one order per item at a time, and the wait ends
	// at the ranked winner or nearest legal fallback. Pure tests of CrawlHoldCA and source pins of the wiring.
	[TestFixture]
	public sealed class CrawlHold01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";
		static readonly CVec Two = new(2, 2);

		// A 32 x 32 map with its first cell at 0,0.
		static int Index(CPos cell) => cell.X >= 0 && cell.X < 32 && cell.Y >= 0 && cell.Y < 32 ? (cell.Y * 32) + cell.X : -1;

		static PlaceAnywhereCA.Rect At(int x, int y) => new(x, y, 1, 1);

		static CPos[] Sorted(CPos aim, CVec dims, params PlaceAnywhereCA.Rect[] rects)
		{
			var keys = new List<ulong>();
			var seen = new bool[32 * 32];
			foreach (var rect in rects)
				CrawlHoldCA.Collect(keys, seen, Index, rect, aim, dims);

			return CrawlHoldCA.Sorted(keys);
		}

		[TestCase(0, false, true)]
		[TestCase(1, false, true)]
		[TestCase(2, false, false)]
		[TestCase(2, true, true)]
		[TestCase(3, true, false)]
		public void OnlyTheDepotMayPreferSetbackOverGain(int rank, bool depot, bool expected)
		{
			Assert.That(CrawlHoldCA.UseRank(rank, depot), Is.EqualTo(expected));
		}

		[Test]
		public void ExpiredHoldRanksOnceBeforeNearest()
		{
			var glue = Source(Logic + "BaseBuilderQueueManagerCA.CrawlHold01.cs");
			var rank = glue.IndexOf("holdRank: true", StringComparison.Ordinal);
			Assert.That(rank, Is.GreaterThan(0).And.LessThan(glue.IndexOf("CrawlHoldListStep(item,", StringComparison.Ordinal)));
			Assert.That(glue, Does.Contain("if (!state.RankTried)").And.Contain("state.RankTried = !more;"));
			Assert.That(glue, Does.Contain("rankedHold: ranked"));
			var code = Source(Logic + "BaseBuilderQueueManagerCA.CrawlNowaste.cs");
			Assert.That(code, Does.Contain("holdRank ? new CrawlPass()").And.Contain("!holdRank || SpaceGapOk(info, shape, cell)"));
		}

		[Test]
		public void ARotatingSearchHoldsOnlyWithTheRowAndAWatchdogToEndIt()
		{
			Assert.That(CrawlHoldCA.RotateHolds(true, true, true), Is.True);
			Assert.That(CrawlHoldCA.RotateHolds(true, false, true), Is.False, "row off: as before");
			Assert.That(CrawlHoldCA.RotateHolds(true, true, false), Is.False, "no watchdog, no new hold");
			Assert.That(CrawlHoldCA.RotateHolds(false, false, false), Is.True, "the plain yield hold is unchanged");
		}

		[Test]
		public void NoSecondOrderWhileOneCanStillLand()
		{
			Assert.That(CrawlHoldCA.OrderInFlight(100, 100, true), Is.True);
			Assert.That(CrawlHoldCA.OrderInFlight(139, 100, true), Is.True);
			Assert.That(CrawlHoldCA.OrderInFlight(140, 100, true), Is.False);
			Assert.That(CrawlHoldCA.OrderInFlight(101, 100, false), Is.False, "a refused cell has failed");
			Assert.That(CrawlHoldCA.OrderInFlight(5, -1, true), Is.False);

			var manager = Source(Logic + "BaseBuilderQueueManagerCA.cs");
			Assert.That(manager, Does.Contain("if (CrawlHoldOrderInFlight(queue, currentBuilding))\n\t\t\t\t\treturn false;"));
			Assert.That(manager, Does.Contain("CrawlHoldNoteOrder(currentBuilding, actorInfo, actorVariant, location.Value, orderString, type);"));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.PerfBbLaneC.cs"), Does.Contain("|| CrawlHoldOrderInFlight(queue, entry.Item))"));
		}

		[Test]
		public void TheNearestLegalCellToTheAimWins()
		{
			var sorted = Sorted(new CPos(10, 0), Two, At(0, 0), At(9, 0), At(5, 0), At(5, 0), At(7, 0));
			Assert.That(sorted, Is.EqualTo(new[] { new CPos(9, 0), new CPos(7, 0), new CPos(5, 0), new CPos(0, 0) }));

			var first = CrawlHoldCA.Scan(sorted, 0, 64, c => c.X <= 7, _ => false);
			Assert.That(first.Found, Is.EqualTo(new CPos(7, 0)));

			// Equal distance: Y, then X.
			var ties = Sorted(new CPos(3, 3), new CVec(1, 1), At(3, 4), At(4, 3), At(2, 3), At(3, 2));
			Assert.That(ties, Is.EqualTo(new[] { new CPos(3, 2), new CPos(2, 3), new CPos(4, 3), new CPos(3, 4) }));
		}

		[Test]
		public void CellsOffTheMapAreSkippedAndOverlapsCountOnce()
		{
			var sorted = Sorted(new CPos(0, 0), new CVec(1, 1), new PlaceAnywhereCA.Rect(-1, -1, 3, 3), new PlaceAnywhereCA.Rect(0, 0, 2, 2));
			Assert.That(sorted, Is.EqualTo(new[] { new CPos(0, 0), new CPos(1, 0), new CPos(0, 1), new CPos(1, 1) }));

			// A sort key gives negative coordinates back.
			var keys = new List<ulong>();
			var next = 0;
			CrawlHoldCA.Collect(keys, new bool[4], _ => next++, new PlaceAnywhereCA.Rect(-3, -2, 2, 2), new CPos(0, 0), new CVec(1, 1));
			Assert.That(CrawlHoldCA.Sorted(keys), Is.EqualTo(new[] { new CPos(-2, -1), new CPos(-2, -2), new CPos(-3, -1), new CPos(-3, -2) }));
		}

		[Test]
		public void TheListIsBuiltOverSeveralVisits()
		{
			Assert.That(CrawlHoldCA.ProvidersPerVisit, Is.EqualTo(16));

			var glue = Source(Logic + "BaseBuilderQueueManagerCA.CrawlHold01.cs");
			Assert.That(glue, Does.Contain("var end = Math.Min(state.Rects.Count, state.NextRect + CrawlHoldCA.ProvidersPerVisit);"));
			Assert.That(glue, Does.Contain("else\n\t\t\t{\n\t\t\t\texit = \"list_sort\";"), "the sort has a visit of its own");
			const string ListVisit = "CrawlHoldListStep(item, actor, bi, aim, state);\n\t\t\t\tKeepPendingAnywhere(queue, item, BuildingType.Building);\n" +
				"\t\t\t\tCrawlHoldHeld(queue, item);\n\t\t\t\treturn true;";
			Assert.That(glue, Does.Contain(ListVisit), "a list visit scans nothing");
		}

		[Test]
		public void AVisitSpendsAtMostItsBudgetAndKeepsTheCursor()
		{
			var cells = Enumerable.Range(0, 10).Select(x => new CPos(x, 0)).ToArray();
			var tested = 0;
			var step = CrawlHoldCA.Scan(cells, 0, 4, _ => { tested++; return false; }, _ => false);
			Assert.That((step.Found, step.Next, tested), Is.EqualTo(((CPos?)null, 4, 4)));
			step = CrawlHoldCA.Scan(cells, step.Next, 4, c => c.X == 6, _ => false);
			Assert.That((step.Found, step.Next), Is.EqualTo(((CPos?)new CPos(6, 0), 7)));
		}

		[Test]
		public void AJustLostOriginIsUsedOnlyWhenTheVisitHasNoOther()
		{
			var cells = new[] { new CPos(1, 0), new CPos(2, 0), new CPos(3, 0) };
			Assert.That(CrawlHoldCA.Scan(cells, 0, 8, _ => true, c => c.X == 1).Found, Is.EqualTo(new CPos(2, 0)));
			Assert.That(CrawlHoldCA.Scan(cells, 0, 8, _ => true, _ => true).Found, Is.EqualTo(new CPos(1, 0)));
		}

		[Test]
		public void NoLegalCellLeavesTodaysFallback()
		{
			var cells = new[] { new CPos(1, 0), new CPos(2, 0) };
			var step = CrawlHoldCA.Scan(cells, 0, 8, _ => false, _ => false);
			Assert.That((step.Found, step.Next), Is.EqualTo(((CPos?)null, 2)));

			var glue = Source(Logic + "BaseBuilderQueueManagerCA.CrawlHold01.cs");
			Assert.That(glue, Does.Contain("if (state.Next >= state.Cells.Length)\n\t\t\t\t\tCrawlHoldExhaust(queue, item, state);"), "a spent list ends the pass");
			Assert.That(glue, Does.Contain("if (state.Exhausted)\n\t\t\t\treturn false;"), "an exhausted pass goes to today's path");
		}

		[Test]
		public void AnOrderThatNeverLandsEndsThePassAfterABoundedNumberOfOrders()
		{
			var cells = Enumerable.Range(0, 100).Select(x => new CPos(x, 0)).ToArray();
			var ordered = new List<CPos>();
			var next = 0;
			var rewound = false;
			while (next < cells.Length && !CrawlHoldCA.OrdersSpent(ordered.Count))
			{
				var step = CrawlHoldCA.Scan(cells, next, 32, _ => true, _ => false);
				ordered.Add(step.Found.Value);
				next = CrawlHoldCA.Resume(rewound, step.Next);
				rewound = true;
			}

			// The nearest cell is tried twice, then the next one, then today's path takes over.
			Assert.That(ordered, Is.EqualTo(new[] { new CPos(0, 0), new CPos(0, 0), new CPos(1, 0) }));

			var glue = Source(Logic + "BaseBuilderQueueManagerCA.CrawlHold01.cs");
			Assert.That(glue, Does.Contain("if (CrawlHoldCA.OrdersSpent(state.Orders))\n\t\t\t{\n\t\t\t\tCrawlHoldExhaust(queue, item, state);"));
			Assert.That(glue, Does.Contain("state.Next = CrawlHoldCA.Resume(state.Rewound, step.Next);\n\t\t\tstate.Rewound = true;\n\t\t\tstate.Orders++;"));
		}

		[Test]
		public void FragileRefineryDefenceAndPlugKeepTheirOwnRules()
		{
			Assert.That(CrawlHoldCA.Applies(true, false, false, true, true, false, false), Is.True);
			Assert.That(CrawlHoldCA.Applies(false, true, false, true, true, false, false), Is.True, "a war factory counts as non-fragile");
			Assert.That(CrawlHoldCA.Applies(false, false, false, true, true, false, false), Is.False, "a fragile item still goes back");
			Assert.That(CrawlHoldCA.Applies(true, false, true, true, true, false, false), Is.False, "refinery");
			Assert.That(CrawlHoldCA.Applies(true, false, false, false, true, false, false), Is.False, "extends no buildable area");
			Assert.That(CrawlHoldCA.Applies(true, false, false, true, false, false, false), Is.False, "placeable anywhere");
			Assert.That(CrawlHoldCA.Applies(true, false, false, true, true, true, false), Is.False, "defence");
			Assert.That(CrawlHoldCA.Applies(true, false, false, true, true, false, true), Is.False, "plug");
		}

		[Test]
		public void TheWatchdogRestartsOnce()
		{
			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.CrawlHold01.cs");
			Assert.That(module, Does.Contain("if (!crawlReady.TryGetValue(item, out var stamp) || stamp.Restarted)\n\t\t\t\treturn false;"));
			Assert.That(module, Does.Contain("stamp.Restarted = true;\n\t\t\tstamp.Tick = world.WorldTick;"));

			// The wait is read from the clock the restart changes.
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.CrawlHold01.cs"),
				Does.Contain("BaseFix02CA.HoldExpired(true, world.WorldTick, baseBuilder.CrawlReadyAt(item), baseBuilder.Info.ReadyWatchdogTicks)"));
		}

		[Test]
		public void TheRowIsOffInCodeArmedOnceInGenericAndRegistered()
		{
			Assert.That(AblationIds.CrawlHold01, Is.EqualTo("crawl_hold_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().CrawlHoldNearest, Is.False, "off in code");

			var ai = Source("packaging/ai.yaml");
			var generic = ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			var classic = ai.IndexOf("BaseBuilderBotModuleCA@classic:", StringComparison.Ordinal);
			const string ArmLine = "\t\tCrawlHoldNearest: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(generic));
			Assert.That(arm, Is.LessThan(classic), "classic unchanged");
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("    BaseBuilderBotModuleCA:\n      CrawlHoldNearest: true\n"));
		}
	}
}
