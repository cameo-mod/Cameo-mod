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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-SPREAD-DIR-01 (USER 12-22; row crawl_spread_dir_01): crawl buildings go as far forward and as far apart as they can, never to the back while a front cell
	// is legal. Pure tests of CrawlSpreadCA and CrawlSpreadPass, and source pins of the wiring.
	[TestFixture]
	public sealed class CrawlSpreadDir01Test
	{
		const int Reach = 8;
		static readonly CVec Three = new(3, 3);
		static readonly CVec[] Tiles = (from x in Enumerable.Range(0, 3) from y in Enumerable.Range(0, 3) select new CVec(x, y)).ToArray();

		// One own 3x3 building at 10,30 and a 3x3 building to place, up to 8 cells away. The edge is 28 cells from the ore in the east and 30 from the field in the north.
		static readonly PlaceAnywhereCA.Rect[] Own = [new(10, 30, 3, 3)];
		static readonly CrawlGoalCA East = new(new CPos(40, 31), 28 * 28, "edge");
		static readonly CrawlGoalCA North = new(new CPos(11, 0), 30 * 30, "field");

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Index(CPos cell) => cell.X >= 0 && cell.X < 64 && cell.Y >= 0 && cell.Y < 64 ? (cell.Y * 64) + cell.X : -1;

		static bool Free(CPos cell) => CrawlSpreadCA.FreeGap(new PlaceAnywhereCA.Rect(cell.X, cell.Y, 3, 3), Own, Reach) >= 1;

		static CrawlSpreadPass Pass(params CrawlGoalCA[] goals) =>
			new(goals, [PlaceAnywhereCA.CandidateRect(10, 30, 3, 3, 3, 3, Reach)], Own, Tiles, Three, Reach,
				CrawlSpreadCA.ProgressPrior, CrawlSpreadCA.GapPrior, Index, 64 * 64, 7);

		static int Run(CrawlSpreadPass pass, Func<CPos, bool> legal)
		{
			var steps = 1;
			while (pass.Step(28, 4, false, legal, _ => false))
			{
				Assert.That(pass.LastTested, Is.LessThanOrEqualTo(28), "a step stays in its grant");
				Assert.That(pass.LastListed && pass.LastTested > 0, Is.False, "a list step tests no cell");
				Assert.That(++steps, Is.LessThanOrEqualTo(60), "the search ends");
			}

			return steps;
		}

		[Test]
		public void ANativeCellWithSomeGainLosesToTheFarForwardOne()
		{
			var pass = Pass(East);
			pass.SetNative(new CPos(14, 30), Tiles, Three, false, false);
			Run(pass, Free);
			Assert.That(pass.NativeSite.Value.Progress, Is.EqualTo(4 * CrawlSpreadCA.Unit), "rank 0 today: it gains");
			Assert.That(pass.NativeSite.Value.Gap, Is.EqualTo(1));
			Assert.That(pass.Winner.Value.Cell, Is.EqualTo(new CPos(20, 30)));
			Assert.That(pass.Winner.Value.Progress, Is.EqualTo(10 * CrawlSpreadCA.Unit));
			Assert.That(pass.Winner.Value.Gap, Is.EqualTo(7), "the gap counts past 4, up to the placement reach");
			Assert.That(pass.Alternative, Is.Not.Null, "the best rejected site is known for the log");
		}

		[Test]
		public void ThePlannersLinkKeepsItsForwardCell()
		{
			var pass = Pass(East);
			pass.SetNative(new CPos(14, 30), Tiles, Three, false, true);
			Assert.That(pass.Step(28, 4, false, Free, _ => false), Is.False);
			Assert.That(pass.Winner.Value.Cell, Is.EqualTo(new CPos(14, 30)));

			// Not forward: it competes like any other.
			var back = Pass(East);
			back.SetNative(new CPos(0, 30), Tiles, Three, false, true);
			Run(back, Free);
			Assert.That(back.Winner.Value.Cell, Is.EqualTo(new CPos(20, 30)));
		}

		[Test]
		public void AReachedGoalHandsOverToTheNext()
		{
			Assert.That(CrawlSpreadCA.Reached(1, 2), Is.True);
			Assert.That(CrawlSpreadCA.Reached(8, 2), Is.True, "two cells away on both axes");
			Assert.That(CrawlSpreadCA.Reached(9, 2), Is.False);

			var reached = new CrawlGoalCA(new CPos(14, 31), 4, "edge");
			var enemy = new CrawlGoalCA(new CPos(60, 31), 48 * 48, "enemy");
			Assert.That(CrawlSpreadCA.Open([reached, North, enemy], 2), Is.EqualTo(new[] { North, enemy }), "the order of the goals stays");

			var pass = Pass([.. CrawlSpreadCA.Open([reached, North], 2)]);
			Run(pass, Free);
			Assert.That(pass.WinnerGoal.Kind, Is.EqualTo("field"));
			Assert.That(pass.Winner.Value.Cell, Is.EqualTo(new CPos(10, 20)));

			var near = new CrawlGoalCA(new CPos(12, 29), 1, "field");
			Assert.That(CrawlSpreadCA.Open([near, reached], 2), Is.EqualTo(new[] { reached }), "all reached: a direction is left");
		}

		[Test]
		public void AGoalWithNoForwardCellGivesTheNextGoalItsTurn()
		{
			var pass = Pass(East, North);
			var steps = Run(pass, c => c.X <= 10 && Free(c));
			Assert.That(pass.WinnerGoal.Kind, Is.EqualTo("field"));
			Assert.That(pass.Winner.Value.Cell, Is.EqualTo(new CPos(10, 20)));
			Assert.That(steps, Is.LessThanOrEqualTo(20));
		}

		[Test]
		public void WithNoForwardCellAFrontCellWinsNeverTheRear()
		{
			var pass = Pass(East);
			pass.SetNative(new CPos(0, 30), Tiles, Three, false, false);
			Run(pass, c => c.X <= 10 && Free(c));
			var site = pass.Winner.Value;
			Assert.That(CrawlSpreadCA.Forward(site), Is.False);
			Assert.That(site.Native, Is.False);
			Assert.That(site.Cell.X, Is.EqualTo(10), "level with the base edge");
			Assert.That(site.Progress, Is.GreaterThan(-CrawlSpreadCA.Unit), "less than one cell behind it");
			Assert.That(site.Gap, Is.InRange(5, 6), "and wide");
			Assert.That(pass.NativeSite.Value.Progress, Is.EqualTo(-10 * CrawlSpreadCA.Unit));
		}

		[Test]
		public void ALegalCellIsNeverRefused()
		{
			// Nothing scanned is legal: the whole list is walked, then today's cell stays.
			var pass = Pass(East, North);
			pass.SetNative(new CPos(0, 30), Tiles, Three, false, false);
			Run(pass, _ => false);
			Assert.That(pass.Winner.Value.Native, Is.True);

			// The deadline ends the search at once with the best site so far.
			var late = Pass(East);
			late.SetNative(new CPos(0, 30), Tiles, Three, false, false);
			Assert.That(late.Step(28, 4, true, Free, _ => false), Is.False);
			Assert.That(late.Winner.Value.Native, Is.True);

			var none = Pass(East);
			Run(none, _ => false);
			Assert.That(none.Winner, Is.Null, "the whole-area search takes over");
		}

		[Test]
		public void TheGapNeverBeatsRealProgress()
		{
			static CrawlSiteCA Site(int sixteenths, int gap, bool lost = false) => new(new CPos(1, 1), sixteenths, gap,
				CrawlSpreadCA.Score(sixteenths, gap, CrawlSpreadCA.ProgressPrior, CrawlSpreadCA.GapPrior), lost, false);

			const int Cell = CrawlSpreadCA.Unit;
			Assert.That(CrawlSpreadCA.Better(Site(Cell, 1), Site(0, 8)), Is.True, "a cell forward beats any gap beside the base");
			Assert.That(CrawlSpreadCA.Better(Site(8 * Cell, 7), Site(3 * Cell, 1)), Is.True, "wide and forward beats close");
			Assert.That(CrawlSpreadCA.Better(Site(5 * Cell, 7), Site(6 * Cell, 1)), Is.True, "one cell less forward for six cells of gap");
			Assert.That(CrawlSpreadCA.Better(Site(4 * Cell, 7), Site(6 * Cell, 1)), Is.False, "two cells less forward is too much");
			Assert.That(CrawlSpreadCA.Better(Site(0, 0), Site(8 * Cell, 8, true)), Is.True, "a site just lost comes last");
			Assert.That(CrawlSpreadCA.Better(Site(Cell, 1), Site(Cell, 1)), Is.False, "a tie keeps the earlier site");
			Assert.That(CrawlSpreadCA.GapMax, Is.LessThan(CrawlSpreadCA.ProgressMin), "for every learned value");
		}

		[Test]
		public void TheGapIsCountedBetweenFootprints()
		{
			var a = new PlaceAnywhereCA.Rect(0, 0, 3, 3);
			Assert.That(CrawlSpreadCA.Gap(a, new PlaceAnywhereCA.Rect(3, 0, 2, 2)), Is.Zero, "touching");
			Assert.That(CrawlSpreadCA.Gap(a, new PlaceAnywhereCA.Rect(4, 0, 2, 2)), Is.EqualTo(1));
			Assert.That(CrawlSpreadCA.Gap(new PlaceAnywhereCA.Rect(5, 4, 2, 2), a), Is.EqualTo(2), "diagonal");
			Assert.That(CrawlSpreadCA.FreeGap(a, [new PlaceAnywhereCA.Rect(40, 0, 2, 2)], Reach), Is.EqualTo(Reach), "up to the placement reach");
		}

		[Test]
		public void EqualDistancesHaveNoMapDirectionBias()
		{
			var goal = new CPos(21, 31);
			var north = 0;
			var west = 0;
			for (var salt = 0u; salt < 64; salt++)
			{
				if (CrawlSpreadCA.Key(new CPos(20, 28), goal, Three, salt) < CrawlSpreadCA.Key(new CPos(20, 32), goal, Three, salt))
					north++;

				if (CrawlSpreadCA.Key(new CPos(18, 30), goal, Three, salt) < CrawlSpreadCA.Key(new CPos(22, 30), goal, Three, salt))
					west++;

				Assert.That(CrawlSpreadCA.Key(new CPos(20, 31), goal, Three, salt), Is.LessThan(CrawlSpreadCA.Key(new CPos(20, 28), goal, Three, salt)), "nearer first");
			}

			Assert.That(north, Is.InRange(16, 48));
			Assert.That(west, Is.InRange(16, 48));
			foreach (var cell in new[] { new CPos(0, 0), new CPos(-3, 7), new CPos(200, -1) })
				Assert.That(CrawlSpreadCA.CellOf(CrawlSpreadCA.Key(cell, goal, Three, 5)), Is.EqualTo(cell));
		}

		[Test]
		public void TheRowOffIsTodayAndOtherOwnersKeepTheirRules()
		{
			const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";
			var rank = Source(Logic + "BaseBuilderQueueManagerCA.CrawlNowaste.cs");
			Assert.That(rank, Does.Contain("var spread = !holdRank && frame != null && CrawlSpreadApplies(actor, refinery, depot);"));
			Assert.That(rank, Does.Contain("if (!depot && !spread && !LostHere(winner.Value) && frame != null &&"), "no early win of the first cell with any gain");
			Assert.That(rank, Does.Contain("if (spread)\n\t\t\t{\n\t\t\t\tvar more = CrawlSpreadStep("));

			var part = Source(Logic + "BaseBuilderQueueManagerCA.CrawlSpreadDir.cs");
			Assert.That(part, Does.Contain("!depot && CrawlSpreadOn && CrawlHoldCA.Applies(RanksCrawl(actor.Name), false, refinery,"), "row off: false for every building");
			Assert.That(part, Does.Contain("frame == null || !CrawlSpreadOn ? frame?.Aim : CrawlSpreadGoals(frame)[0].Cell;"), "row off: the first goal, as before");
			Assert.That(part, Does.Contain("&& !baseBuilder.PlacementMasked(info.Name, cell)"), "reserved refinery sites are not legal");
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.CrawlHold01.cs"), Does.Contain("if (CrawlOpenAim(frame) is not CPos aim ||"));

			Assert.That(AblationIds.CrawlSpreadDir01, Is.EqualTo("crawl_spread_dir_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().CrawlSpreadDir, Is.False, "off in code");

			var ai = Source("packaging/ai.yaml");
			const string ArmLine = "\t\tCrawlSpreadDir: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal)));
			Assert.That(arm, Is.LessThan(ai.IndexOf("BaseBuilderBotModuleCA@classic:", StringComparison.Ordinal)), "classic unchanged");
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("    BaseBuilderBotModuleCA:\n      CrawlSpreadDir: true\n"));
		}
	}
}
