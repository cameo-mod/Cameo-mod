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
	// CRAWL-PATH5-01, slice P2 (USER 12-25; row crawl_path5_01): the plan one bot keeps, and how a finished building gets its ground. Pure tests.
	[TestFixture]
	public sealed class CrawlPlan01Test
	{
		static readonly CrawlPieceCA Barracks = Piece("barracks", 2, 2);
		static readonly CrawlPieceCA Factory = Piece("factory", 3, 2);
		static readonly CrawlPieceCA Radar = Piece("radar", 2, 2);
		static readonly CrawlPieceCA Turret = Piece("turret", 1, 1, CrawlKindCA.Other);
		static readonly CrawlPieceCA Refinery = Piece("refinery", 3, 3, CrawlKindCA.Refinery);
		static readonly CrawlPieceCA Filler = Piece("plant", 2, 2, CrawlKindCA.Filler);
		static readonly CPos Goal = new(40, 0);

		static CrawlPieceCA Piece(string name, int w, int h, CrawlKindCA kind = CrawlKindCA.Real, params CVec[] exits) =>
			new(name, 0, kind, (from x in Enumerable.Range(0, w) from y in Enumerable.Range(0, h) select new CVec(x, y)).ToArray(), exits, new CVec(w, h), 3, true);

		static CrawlPlannedCA At(CrawlPieceCA piece, int x, int y) => new(piece, new CPos(x, y), 0, 0, false);

		static CrawlWantCA Want(CrawlPieceCA piece, bool started = false) => new(piece, started);

		static CrawlPlanCA Plan(params CrawlPlannedCA[] spots)
		{
			var plan = new CrawlPlanCA();
			plan.Begin(Goal, 0);
			plan.Extend(spots);
			return plan;
		}

		// barracks 4..5, factory 10..12, radar 16..17; all on the rows 0 and 1.
		static CrawlPlanCA Three() => Plan(At(Barracks, 4, 0), At(Factory, 10, 0), At(Radar, 16, 0));

		static int Kept(CrawlPlanCA plan, List<CrawlPieceCA> open, params CrawlWantCA[] wants) => CrawlPlanCA.Kept(plan.Spots, wants, _ => true, open);

		[Test]
		public void NoOtherBuildingAndNoDefenceTakesPlannedGround()
		{
			var plan = Three();
			foreach (var building in new[] { Turret, Factory, Radar })
				Assert.That(plan.Closed(building, new CPos(4, 0), null, out _), Is.True, building.Name);

			Assert.That(plan.Closed(Turret, new CPos(3, 1), null, out _), Is.True, "nor the free ring around it");
			Assert.That(plan.Closed(Turret, new CPos(8, 0), null, out _), Is.False, "ground between two spots is open");
			Assert.That(plan.Closed(Barracks, new CPos(4, 0), null, out _), Is.False, "its own spot");
		}

		[Test]
		public void ADefenceNeverClosesAPlannedExit()
		{
			var plan = Plan(At(Piece("dock", 2, 2, CrawlKindCA.Real, new CVec(0, 4)), 4, 0));
			Assert.That(plan.Closed(Turret, new CPos(4, 4), null, out _), Is.True);
			Assert.That(plan.Closed(Turret, new CPos(6, 4), null, out _), Is.False);
		}

		[Test]
		public void ARefineryIsNeverClosedOutAndThePlanGivesWay()
		{
			var plan = Three();
			var ask = new CrawlAskCA();
			Assert.That(plan.Closed(Refinery, new CPos(10, 0), ask, out _), Is.False);
			plan.NoteOrder(new object(), Refinery, new CPos(10, 0), 100);
			Assert.That(plan.Spots.Select(s => s.Piece.Name), Is.EqualTo(new[] { "barracks" }), "the plan ends before the first spot it took");
			Assert.That(plan.Orders, Is.EqualTo(1), "and its ground is taken until it stands");
		}

		[Test]
		public void ARefineryFinishedWhileThePlanIsDrawnAgainIsPlacedAtOnce()
		{
			var plan = Plan();
			var before = plan.Revision;
			Assert.That(plan.Closed(Refinery, new CPos(10, 0), new CrawlAskCA(), out _), Is.False, "no wait for the new plan");
			plan.NoteOrder(new object(), Refinery, new CPos(10, 0), 100);
			Assert.That(plan.Revision, Is.Not.EqualTo(before), "the drawing begun before is void");
		}

		[Test]
		public void AfterASearchWithoutACellTheFarthestSpotOpensAndThenEverySpot()
		{
			var plan = Three();
			var ask = new CrawlAskCA();
			Assert.That(plan.Closed(Turret, new CPos(4, 0), ask, out _), Is.True);
			Assert.That(plan.Closed(Turret, new CPos(16, 0), ask, out _), Is.True);
			Assert.That(plan.Closed(Turret, new CPos(10, 0), ask, out _), Is.True);
			Assert.That(ask.Open(), Is.True);
			Assert.That(ask.Opens, Is.EqualTo(2));
			Assert.That(plan.Closed(Turret, new CPos(16, 0), ask, out _), Is.False);
			Assert.That(plan.Closed(Turret, new CPos(10, 0), ask, out _), Is.True);
			Assert.That(ask.Open(), Is.True, "again no cell");
			Assert.That(plan.Closed(Turret, new CPos(4, 0), ask, out _), Is.False);
		}

		[Test]
		public void APlanThatRefusedNothingIsNotTheCause()
		{
			var ask = new CrawlAskCA();
			Assert.That(ask.Open(), Is.False, "the usual end of the search decides");
			ask.Late();
			Assert.That(ask.Opens, Is.EqualTo(int.MaxValue));
		}

		[Test]
		public void ALateBuildingGetsOneOpeningOnly()
		{
			var plan = Three();
			var ask = new CrawlAskCA();
			plan.Closed(Radar, new CPos(10, 0), ask, out _);
			ask.Late();
			Assert.That(ask.Opens, Is.EqualTo(1));
			plan.Closed(Radar, new CPos(4, 0), ask, out _);
			ask.Late();
			Assert.That(ask.Opens, Is.EqualTo(1), "the next one needs a search that ended");
		}

		[Test]
		public void TheThirdRefusalAtTheOrderOpensThePlan()
		{
			var plan = Three();
			var ask = new CrawlAskCA();
			Assert.That(ask.Strike(), Is.True);
			Assert.That(ask.Strike(), Is.True);
			Assert.That(ask.Strike(), Is.False);
			Assert.That(plan.Closed(Turret, new CPos(4, 0), ask, out _), Is.False);
		}

		[Test]
		public void TwoFinishedBuildingsNeverTakeTheSameGround()
		{
			var plan = Three();
			var first = new object();
			plan.NoteOrder(first, Barracks, new CPos(4, 0), 100);
			Assert.That(plan.Spots.Select(s => s.Piece.Name), Is.EqualTo(new[] { "factory", "radar" }), "a piece on its own spot costs the others nothing");
			Assert.That(plan.Closed(Radar, new CPos(5, 1), new CrawlAskCA(), out _), Is.True);
			Assert.That(plan.OnOrder(Radar, new CPos(5, 1)), Is.True);
			Assert.That(plan.InOrder(first), Is.True);

			plan.Settle(s => s.Cell == new CPos(4, 0), 110);
			Assert.That(plan.Orders, Is.EqualTo(0), "it stands: the engine's test covers the ground now");
		}

		[Test]
		public void AnOrderThatDidNotLandIsForgotten()
		{
			var plan = Three();
			var item = new object();
			plan.NoteOrder(item, Barracks, new CPos(4, 0), 100);
			plan.Settle(_ => false, 100 + CrawlPlanCA.OrderTicks - 1);
			Assert.That(plan.Orders, Is.EqualTo(1));
			plan.Settle(_ => false, 100 + CrawlPlanCA.OrderTicks);
			Assert.That(plan.Orders, Is.EqualTo(0));

			plan.NoteOrder(item, Factory, new CPos(10, 0), 200);
			plan.Asked(item);
			Assert.That(plan.Orders, Is.EqualTo(0), "the building is looked at again, so it was not placed");
		}

		[Test]
		public void ADefenceOrderHoldsNoGround()
		{
			var plan = Three();
			plan.NoteOrder(new object(), Turret, new CPos(8, 0), 100);
			Assert.That(plan.Orders, Is.EqualTo(0));
			Assert.That(plan.Spots, Has.Count.EqualTo(3));
		}

		[Test]
		public void ANewGoalGivesEverySpotBack()
		{
			var plan = Three();
			plan.Begin(new CPos(0, 40), 50);
			Assert.That(plan.Spots, Is.Empty);
			Assert.That(plan.Closed(Turret, new CPos(4, 0), null, out _), Is.False);
			Assert.That(CrawlPlanCA.SameGoal(Goal, new CPos(44, 3)), Is.True, "a few cells are the same goal");
			Assert.That(CrawlPlanCA.SameGoal(Goal, new CPos(0, 40)), Is.False);
		}

		[Test]
		public void ABuildingWithoutASpotCutsOnlyWhatItTouches()
		{
			var plan = Three();
			plan.Take(At(Piece("lab", 2, 2), 13, 0));
			Assert.That(plan.Spots.Select(s => s.Piece.Name), Is.EqualTo(new[] { "barracks", "lab" }));
		}

		[Test]
		public void AnUnchangedForecastKeepsThePlan()
		{
			var open = new List<CrawlPieceCA>();
			Assert.That(Kept(Three(), open, Want(Barracks, true), Want(Factory), Want(Radar)), Is.EqualTo(3));
			Assert.That(open, Is.Empty);
			Assert.That(Kept(Three(), open, Want(Radar), Want(Factory), Want(Barracks)), Is.EqualTo(3), "another order alone moves nothing");
		}

		[Test]
		public void ANewWishWaitsBehindThePlanUntilItsProductionStarts()
		{
			var lab = Piece("lab", 2, 2);
			var open = new List<CrawlPieceCA>();
			Assert.That(Kept(Three(), open, Want(Barracks, true), Want(Factory), Want(Radar), Want(lab)), Is.EqualTo(3));
			Assert.That(open.Select(p => p.Name), Is.EqualTo(new[] { "lab" }));

			Assert.That(Kept(Three(), open, Want(Barracks, true), Want(lab, true), Want(Factory), Want(Radar)), Is.EqualTo(1), "it is built now: it goes before the wishes");
			Assert.That(open.Select(p => p.Name), Is.EqualTo(new[] { "lab", "factory", "radar" }));
		}

		[Test]
		public void AnUnwantedBuildingLosesItsSpot()
		{
			var open = new List<CrawlPieceCA>();
			Assert.That(Kept(Three(), open, Want(Barracks), Want(Radar)), Is.EqualTo(1));
			Assert.That(open.Select(p => p.Name), Is.EqualTo(new[] { "radar" }));
		}

		[Test]
		public void AFillerStaysOnlyWhileNoRealBuildingWaits()
		{
			var plan = Plan(At(Barracks, 4, 0), At(Filler, 10, 0));
			var open = new List<CrawlPieceCA>();
			Assert.That(Kept(plan, open, Want(Barracks)), Is.EqualTo(2));
			Assert.That(Kept(plan, open, Want(Barracks), Want(Radar)), Is.EqualTo(1));
			Assert.That(open.Select(p => p.Name), Is.EqualTo(new[] { "radar" }));
		}

		[Test]
		public void BadGroundEndsThePlanThere()
		{
			var open = new List<CrawlPieceCA>();
			var plan = Three();
			Assert.That(CrawlPlanCA.Kept(plan.Spots, [Want(Barracks), Want(Factory), Want(Radar)], i => i != 1, open), Is.EqualTo(1));
			Assert.That(open.Select(p => p.Name), Is.EqualTo(new[] { "factory", "radar" }));
		}

		[Test]
		public void WithoutProgressThePlanEndsAndRestsUntilSomethingChanges()
		{
			var plan = Three();
			Assert.That(plan.Resting(1499, 1500, false, 7, out _), Is.False);
			Assert.That(plan.Resting(1500, 1500, false, 7, out var ended), Is.True);
			Assert.That(ended, Is.True);
			Assert.That(plan.Spots, Is.Empty, "no old reservation stays behind");
			Assert.That(plan.Resting(1525, 1500, false, 7, out ended), Is.True);
			Assert.That(ended, Is.False);
			Assert.That(plan.Resting(1550, 1500, false, 8, out _), Is.False, "a building started, stands or was lost");
			Assert.That(plan.Resting(3049, 1500, false, 8, out _), Is.False, "with the full time again");
		}

		[Test]
		public void ProductionIsProgress()
		{
			var plan = Three();
			Assert.That(plan.Resting(1400, 1500, true, 7, out _), Is.False);
			Assert.That(plan.Resting(2800, 1500, false, 7, out _), Is.False);
			Assert.That(plan.Spots, Has.Count.EqualTo(3));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules", file)).Replace("\r\n", "\n");

		[Test]
		public void ABuildingWhoseSpotGaveNoOrderGoesBackToTodaysSearches()
		{
			var world = Source("BotModuleLogic/BaseBuilderQueueManagerCA.CrawlPath5.cs");
			var placing = world.IndexOf("active = FinishReadyPlacement(bot, queue, item, actor, null, BuildingType.Building, cell", StringComparison.Ordinal);
			var missed = world.IndexOf("if (!baseBuilder.CrawlPlan.InOrder(item))\n\t\t\t{\n\t\t\t\tbaseBuilder.CrawlAskOf(item).Missed = true;", StringComparison.Ordinal);
			Assert.That(placing, Is.GreaterThan(0));
			Assert.That(missed, Is.GreaterThan(placing), "read right after the placement");

			var gone = world.IndexOf("if (ask.Missed)\n\t\t\t\treturn false;", StringComparison.Ordinal);
			Assert.That(gone, Is.GreaterThan(0));
			Assert.That(gone, Is.LessThan(world.IndexOf("var own = plan.IndexOf(piece);", StringComparison.Ordinal)), "before any spot is looked at");
			Assert.That(world.Split("!baseBuilder.FragileRearRefinerySpace(actor, cell)").Length - 1, Is.EqualTo(2), "a planned spot and a finished building both keep off the refinery site");
		}

		[Test]
		public void ThePlanStepsOnlyInATickWithoutAnySearchOfTheBot()
		{
			var module = Source("BaseBuilderBotModuleCA.CrawlPath5.cs");
			Assert.That(module, Does.Contain("foreach (var b in builders)\n\t\t\t\tif (b != null && b.SearchedThisTick)\n\t\t\t\t\treturn;\n\n\t\t\tCrawlPlanner?.CrawlPath5Step();"));
			Assert.That(module.Split("CrawlPath5Step()").Length - 1, Is.EqualTo(1), "no other way in");
			Assert.That(module, Does.Contain("crawlAsking = null;\n\t\t\tif (!item.Done)\n\t\t\t\treturn;"), "an unfinished building leaves nobody asking");
		}

		[Test]
		public void AProductionThatStandsStillIsNoProgress()
		{
			var world = Source("BotModuleLogic/BaseBuilderQueueManagerCA.CrawlPath5.cs");
			Assert.That(world, Does.Contain("var busy = plan.Orders > 0 || (work != 0 && work != crawlWork);"));
			Assert.That(world, Does.Contain("* 31 + head.RemainingTime);"));
		}
	}
}
