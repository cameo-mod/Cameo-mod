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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-PATH5-01 and TEAM-CRAWL-01 (USER 12-25; row crawl_path5_01): five buildings ahead with their footprints, one chain for allied bots. Pure tests.
	[TestFixture]
	public sealed class CrawlPath501Test
	{
		const int Reach = 3;
		const int GoalReach = 2;

		static readonly PlaceAnywhereCA.Rect[] Own = [new(0, 0, 1, 1)];
		static readonly CrawlProviderCA[] Base = [new(Own[0], 0, false, false)];
		static readonly CrawlPieceCA Small = Piece("small", 1, 1);
		static readonly CrawlPieceCA Wide = Piece("wide", 3, 2);

		static CrawlPieceCA Piece(string name, int w, int h, int builder = 0, CrawlKindCA kind = CrawlKindCA.Real) =>
			new(name, builder, kind, (from x in Enumerable.Range(0, w) from y in Enumerable.Range(0, h) select new CVec(x, y)).ToArray(), [], new CVec(w, h), Reach, true);

		static CrawlPlannedCA At(CrawlPieceCA piece, int x, int y) => new(piece, new CPos(x, y), 0, 0, false);

		static CrawlGoalCA East(int x) => new(new CPos(x, 0), x * x, "field");

		static bool OnMap(CPos cell) => cell.X is >= -20 and < 60 && cell.Y is >= -20 and < 60;

		static CrawlPathPass Team(CrawlGoalCA goal, CrawlRefSiteCA? site, CrawlProviderCA[] providers, bool allies, params CrawlPieceCA[] pieces) =>
			new(pieces, goal, GoalReach, providers, providers.Select(p => p.Rect).ToArray(), site, CrawlSpreadCA.ProgressPrior, CrawlSpreadCA.GapPrior, 1, (_, _) => allies, OnMap);

		static CrawlPathPass Pass(CrawlGoalCA goal, CrawlRefSiteCA? site, params CrawlPieceCA[] pieces) => Team(goal, site, Base, false, pieces);

		static CrawlPieceCA[] Five(CrawlPieceCA piece) => Enumerable.Repeat(piece, 5).ToArray();

		static int Run(CrawlPathPass pass, int tests, Func<int, CPos, bool> legal, Func<CPos, bool> lost = null)
		{
			var steps = 1;
			while (pass.Step(tests, legal, lost ?? (_ => false)))
			{
				Assert.That(pass.LastTested, Is.LessThanOrEqualTo(tests), "a step stays in its grant");
				Assert.That(++steps, Is.LessThanOrEqualTo(400), "the search ends");
			}

			return steps;
		}

		static CPos[] Cells(CrawlPathPass pass) => pass.Path.Select(p => p.Cell).ToArray();

		[Test]
		public void FivePiecesGoStraightToTheGoalAtFullDistance()
		{
			var pass = Pass(East(30), null, Five(Small));
			Run(pass, 28, (_, _) => true);
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(3, 0), new CPos(6, 0), new CPos(9, 0), new CPos(12, 0), new CPos(15, 0) }));
			Assert.That(pass.Path.Select(p => p.Gap), Is.All.EqualTo(2));
			Assert.That(pass.Path.Select(p => p.Progress), Is.All.EqualTo(3 * CrawlSpreadCA.Unit));
			Assert.That(pass.DeadEnds, Is.EqualTo(0));
			Assert.That(pass.Served, Is.False, "the goal is still far away");
			Assert.That(pass.Skipped, Is.Empty);
			Assert.That(pass.Tested, Is.EqualTo(5), "the best cell is asked first and a full path is taken at once, so free ground costs one test per piece");
		}

		[Test]
		public void FarFromTheGoalTheCrawlStaysOnTheStraightLine()
		{
			// 56 cells away, one and two cells beside the line cost less than 1/16 cell of progress: 3,0 and 3,-1 and 3,-2 have the same score.
			Assert.That(CrawlSpreadCA.Length(56 * 56 + 2 * 2), Is.EqualTo(CrawlSpreadCA.Length(56 * 56)));
			var pass = Pass(East(59), null, Five(Small));
			Run(pass, 28, (_, _) => true);
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(3, 0), new CPos(6, 0), new CPos(9, 0), new CPos(12, 0), new CPos(15, 0) }));

			// A real tie, the same distance on both sides, still goes to the smaller Y.
			var beside = Pass(East(59), null, Small);
			Run(beside, 28, (_, c) => c.Y != 0);
			Assert.That(beside.Path[0].Cell, Is.EqualTo(new CPos(3, -1)));
		}

		[Test]
		public void RealFootprintsNeverOverlapAndKeepAFreeRing()
		{
			var pass = Pass(East(40), null, Wide, Small, Wide, Small, Wide);
			Run(pass, 28, (_, _) => true);
			Assert.That(pass.Path.Select(p => p.Piece.Name), Is.EqualTo(new[] { "wide", "small", "wide", "small", "wide" }));
			for (var i = 0; i < pass.Path.Count; i++)
				for (var j = 0; j < i; j++)
					Assert.That(CrawlSpreadCA.Gap(pass.Path[i].Rect, pass.Path[j].Rect), Is.GreaterThanOrEqualTo(1), $"{i} and {j}");
		}

		[Test]
		public void ADeadEndGivesWayToTheLongerPath()
		{
			// 3,0 is the best first cell, but nothing is legal behind it. 2,3 is a little worse and leads on along y = 6.
			var ground = new HashSet<CPos> { new(3, 0), new(2, 3), new(5, 6), new(8, 6), new(11, 6), new(14, 6) };
			var pass = Pass(East(30), null, Five(Small));
			Run(pass, 28, (_, c) => ground.Contains(c));
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(2, 3), new CPos(5, 6), new CPos(8, 6), new CPos(11, 6), new CPos(14, 6) }));
			Assert.That(pass.DeadEnds, Is.EqualTo(1));
		}

		[Test]
		public void WithOnlyDeadEndsTheOneNearestToTheGoalStands()
		{
			var ground = new HashSet<CPos> { new(3, 0), new(2, 3), new(5, 6) };
			var pass = Pass(East(30), null, Five(Small));
			Run(pass, 28, (_, c) => ground.Contains(c));
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(2, 3), new CPos(5, 6) }));
			Assert.That(pass.Served, Is.False);
			Assert.That(pass.DeadEnds, Is.EqualTo(2));
		}

		[Test]
		public void NoPieceStandsOnTheRefinerySite()
		{
			// Reach 1 behind a free ring: this site is never in reach, so all five are laid.
			var site = new CrawlRefSiteCA(new(6, 0, 1, 1), new(5, -1, 3, 3), 1, 0);
			var pass = Pass(East(30), site, Five(Small));
			Run(pass, 28, (_, _) => true);
			Assert.That(pass.Path, Has.Count.EqualTo(5));
			Assert.That(pass.Path.Any(p => CrawlPathPass.Overlaps(p.Rect, site.Kept)), Is.False);
			Assert.That(pass.Path[1].Cell, Is.EqualTo(new CPos(6, -2)), "straight ahead is closed: beside the site");
		}

		[Test]
		public void ASiteAlreadyInReachNeedsNoPath()
		{
			var site = new CrawlRefSiteCA(new(3, 0, 1, 1), new(2, -1, 3, 3), Reach, 1);
			var allied = Team(East(30), site, Base, true, Five(Small));
			Run(allied, 28, (_, _) => true);
			Assert.That(allied.Path, Is.Empty, "the ally may build his refinery beside the base");

			var alone = Team(East(30), site, Base, false, Five(Small));
			Run(alone, 28, (_, _) => true);
			Assert.That(alone.Path, Is.Not.Empty, "without the lobby option the base does not carry him");
			Assert.That(alone.Served, Is.False);
		}

		[Test]
		public void ThePathEndsAtTheGoal()
		{
			var pass = Pass(East(8), null, Five(Small));
			Run(pass, 28, (_, _) => true);
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(3, 0), new CPos(6, 0) }));
			Assert.That(pass.Served, Is.True, "two cells before the ore is there, not a dead end");
			Assert.That(pass.DeadEnds, Is.EqualTo(0));
		}

		[Test]
		public void AJustLostCellIsTheLastChoice()
		{
			var pass = Pass(East(30), null, Small);
			Run(pass, 28, (_, _) => true, c => c == new CPos(3, 0));
			Assert.That(pass.Path[0].Cell, Is.Not.EqualTo(new CPos(3, 0)));
			Assert.That(pass.Path[0].Lost, Is.False);

			var only = Pass(East(30), null, Small);
			Run(only, 28, (_, c) => c == new CPos(3, 0), _ => true);
			Assert.That(only.Path[0].Cell, Is.EqualTo(new CPos(3, 0)));
			Assert.That(only.Path[0].Lost, Is.True);
		}

		[Test]
		public void NoLegalForwardCellGivesNoPath()
		{
			var pass = Pass(East(30), null, Five(Small));
			Run(pass, 28, (_, _) => false);
			Assert.That(pass.Path, Is.Empty);
			Assert.That(pass.Served, Is.False);
		}

		[Test]
		public void ASmallGrantGivesTheSamePath()
		{
			var ground = new HashSet<CPos> { new(3, 0), new(2, 3), new(5, 6), new(8, 6), new(11, 6), new(14, 6) };
			var one = Pass(East(30), null, Five(Small));
			var many = Pass(East(30), null, Five(Small));
			Assert.That(Run(one, 1, (_, c) => ground.Contains(c)), Is.GreaterThan(Run(many, 1000, (_, c) => ground.Contains(c))));
			Assert.That(Cells(one), Is.EqualTo(Cells(many)));
		}

		[Test]
		public void ASpotIsClosedToEverythingButItsPiece()
		{
			var plan = new[] { At(Small, 3, 0), At(Wide with { Builder = 1 }, 6, 0) };
			var wall = Small with { Name = "wall", Kind = CrawlKindCA.Other };
			Assert.That(CrawlSpotsCA.Taken(plan, Small, new CPos(3, 0)), Is.Null, "its own piece");
			Assert.That(CrawlSpotsCA.Taken(plan, Small with { Builder = 1 }, new CPos(3, 0)), Is.EqualTo(new CrawlOpeningCA(new CPos(3, 0), 0, false)), "the ally's building of the same type");
			Assert.That(CrawlSpotsCA.Taken(plan, wall, new CPos(4, 1)), Is.EqualTo(new CrawlOpeningCA(new CPos(4, 1), 0, true)), "the free ring");
			Assert.That(CrawlSpotsCA.Taken(plan, wall, new CPos(5, 0)), Is.EqualTo(new CrawlOpeningCA(new CPos(5, 0), 1, false)), "the ally's ring");
			Assert.That(CrawlSpotsCA.Taken(plan, wall, new CPos(3, 2)), Is.Null, "two cells away");
			Assert.That(CrawlSpotsCA.Taken([At(Small with { Exits = [new CVec(0, 3)] }, 3, 0)], wall, new CPos(3, 3)), Is.Not.Null, "the exit");
			Assert.That(CrawlSpotsCA.Taken([], wall, new CPos(3, 0)), Is.Null, "no plan, nothing reserved");
		}

		[Test]
		public void AFillerIsOpenToAnyLinkThatFits()
		{
			var plan = new[] { At(Wide with { Kind = CrawlKindCA.Filler }, 3, 0) };
			Assert.That(CrawlSpotsCA.Taken(plan, Small, new CPos(4, 1)), Is.Null);
			Assert.That(CrawlSpotsCA.Taken(plan, Small, new CPos(6, 0)), Is.Not.Null, "beside the footprint is still the free ring");
			Assert.That(CrawlSpotsCA.Taken(plan, Piece("tall", 1, 3), new CPos(3, 0)), Is.Not.Null, "too tall");
			Assert.That(CrawlSpotsCA.Taken(plan, Small with { Kind = CrawlKindCA.Other }, new CPos(4, 1)), Is.Not.Null, "a defence is no link");
		}

		[Test]
		public void TheRefinerySiteTakesOnlyItsRefinery()
		{
			var site = new CrawlRefSiteCA(new(6, 0, 3, 2), new(5, -1, 5, 4), Reach, 1);
			var refinery = Piece("refinery", 3, 2, 1, CrawlKindCA.Refinery);
			Assert.That(CrawlSpotsCA.OnSite(site, refinery, site.Site), Is.False);
			Assert.That(CrawlSpotsCA.OnSite(site, refinery with { Builder = 0 }, site.Site), Is.True, "another member's refinery");
			Assert.That(CrawlSpotsCA.OnSite(site, Small, new(5, 0, 1, 1)), Is.True);
			Assert.That(CrawlSpotsCA.OnSite(site, Small, new(4, 0, 1, 1)), Is.False);
		}

		[Test]
		public void TheFarthestOwnSpotOpensBeforeTheTeams()
		{
			var own1 = new CrawlOpeningCA(new CPos(3, 0), 1, true);
			var own3 = new CrawlOpeningCA(new CPos(9, 0), 3, true);
			var team4 = new CrawlOpeningCA(new CPos(12, 0), 4, false);
			Assert.That(CrawlSpotsCA.Better(own3, own1), Is.True);
			Assert.That(CrawlSpotsCA.Better(own1, team4), Is.True);
			Assert.That(CrawlSpotsCA.Better(team4, own1), Is.False);
			Assert.That(CrawlSpotsCA.Better(own1, own1), Is.False, "a tie keeps the earlier cell");

			var plan = new[] { At(Small, 3, 0), At(Small, 6, 0), At(Small, 9, 0) };
			Assert.That(CrawlSpotsCA.Cut(plan, 1), Is.EqualTo(new[] { plan[0] }), "the plan ends before the opened spot");
		}

		[Test]
		public void AServedPathIsTakenAtOnceAndADeadEndIsNot()
		{
			var site = new CrawlRefSiteCA(new(9, 3, 1, 1), new(8, 2, 3, 3), Reach, 0);
			var ground = new HashSet<CPos> { new(3, -1), new(5, -1), new(7, 0), new(3, 3), new(6, 4) };
			var first = Pass(East(12), site, Five(Small));
			Run(first, 28, (_, c) => ground.Contains(c));
			Assert.That(Cells(first), Is.EqualTo(new[] { new CPos(3, -1), new CPos(5, -1), new CPos(7, 0) }));
			Assert.That(first.Served, Is.True);
			Assert.That(first.DeadEnds, Is.EqualTo(0));

			ground.Remove(new CPos(7, 0));
			var second = Pass(East(12), site, Five(Small));
			Run(second, 28, (_, c) => ground.Contains(c));
			Assert.That(Cells(second), Is.EqualTo(new[] { new CPos(3, 3), new CPos(6, 4) }));
			Assert.That(second.Served, Is.True);
			Assert.That(second.DeadEnds, Is.EqualTo(1));
		}

		[Test]
		public void EvenARefineryPieceNeverStandsOnTheKeptGround()
		{
			// The refinery of the site has its own way to be placed; the caller never passes it. Were it passed, it would still not be laid there.
			var site = new CrawlRefSiteCA(new(3, 0, 1, 1), new(2, -1, 3, 3), 1, 0);
			var pass = Pass(East(30), site, Piece("refinery", 1, 1, 0, CrawlKindCA.Refinery));
			Run(pass, 28, (_, _) => true);
			Assert.That(pass.Path, Has.Count.EqualTo(1));
			Assert.That(CrawlPathPass.Overlaps(pass.Path[0].Rect, site.Kept), Is.False);
		}

		[Test]
		public void AlliesCarryEachOtherWhenTheLobbyAllowsIt()
		{
			var ally = Small with { Name = "ally", Builder = 1 };
			var together = Team(East(30), null, Base, true, Small, ally, Small);
			Run(together, 28, (_, _) => true);
			Assert.That(Cells(together), Is.EqualTo(new[] { new CPos(3, 0), new CPos(6, 0), new CPos(9, 0) }));
			Assert.That(together.Path.Select(p => p.Piece.Builder), Is.EqualTo(new[] { 0, 1, 0 }));
		}

		[Test]
		public void APieceWithNothingToStandBesideIsSkippedAndTheChainGoesOn()
		{
			var ally = Small with { Name = "ally", Builder = 1 };
			var asked = new List<int>();
			var pass = Team(East(30), null, Base, false, ally, Small, ally, Small);
			Run(pass, 28, (i, _) => { asked.Add(i); return true; });
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(3, 0), new CPos(6, 0) }));
			Assert.That(pass.Skipped, Is.EqualTo(new[] { 0, 2 }));
			Assert.That(asked, Is.EqualTo(new[] { 1, 3 }), "the world is not asked for a piece nobody carries");
			Assert.That(pass.DeadEnds, Is.EqualTo(0), "no other path could lay it either");
		}

		[Test]
		public void APieceTooBigForTheGroundIsSkippedAndTheNextOneGoesOn()
		{
			var pass = Pass(East(30), null, Small, Wide, Small);
			Run(pass, 1000, (i, _) => i != 1);
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(3, 0), new CPos(6, 0) }));
			Assert.That(pass.Skipped, Is.EqualTo(new[] { 1 }));
			Assert.That(pass.DeadEnds, Is.EqualTo(CrawlPathPass.Firsts), "another first cell might have helped it");
		}

		[Test]
		public void WithoutTheLobbyOptionAnAllyBuildsForwardOfHisOwn()
		{
			var ally = Small with { Name = "ally", Builder = 1 };
			var ahead = Team(East(30), null, [Base[0], new(new(5, 4, 1, 1), 1, false, false)], false, Small, ally);
			Run(ahead, 28, (_, _) => true);
			Assert.That(Cells(ahead), Is.EqualTo(new[] { new CPos(3, 0), new CPos(8, 1) }));

			// His base lies behind the front of the chain: forward counts from his own building, not from the last piece.
			var behind = Team(East(30), null, [Base[0], new(new(0, 6, 1, 1), 1, false, false)], false, Small, Small, ally);
			Run(behind, 28, (_, _) => true);
			Assert.That(Cells(behind), Is.EqualTo(new[] { new CPos(3, 0), new CPos(6, 0), new CPos(3, 3) }));
		}

		[Test]
		public void ASelfOnlyAreaCarriesOnlyWhatItProduces()
		{
			CrawlProviderCA[] silent = [Base[0] with { SelfOnly = true }];
			CrawlProviderCA[] yard = [Base[0] with { SelfOnly = true, Produces = true }];
			var ally = Small with { Name = "ally", Builder = 1 };
			var none = Team(East(30), null, silent, true, Small);
			Run(none, 28, (_, _) => true);
			Assert.That(none.Path, Is.Empty, "the engine refuses its owner's buildings too");

			var own = Team(East(30), null, yard, true, Small);
			Run(own, 28, (_, _) => true);
			Assert.That(own.Path, Has.Count.EqualTo(1));

			var other = Team(East(30), null, yard, true, ally);
			Run(other, 28, (_, _) => true);
			Assert.That(other.Path, Is.Empty);
		}

		[Test]
		public void APieceThatGivesNoAreaCarriesNobody()
		{
			var pass = Pass(East(30), null, Small with { Name = "silent", GivesArea = false }, Small);
			Run(pass, 28, (_, _) => true);
			Assert.That(pass.Path, Has.Count.EqualTo(2));
			Assert.That(pass.Path[0].Cell, Is.EqualTo(new CPos(3, 0)));
			Assert.That(CrawlPathPass.InReach(Own[0], pass.Path[1].Rect, Reach), Is.True, "the second one stands beside the base");
		}

		[Test]
		public void OnlyTheFrontOfABigTeamIsScored()
		{
			var providers = (from x in Enumerable.Range(-19, 20) from y in Enumerable.Range(-10, 20) select new CrawlProviderCA(new(x, y, 1, 1), 0, false, false)).ToArray();
			var pass = Team(East(30), null, providers, true, Small);
			Assert.That(pass.Step(1, (_, _) => false, _ => false), Is.True);
			Assert.That(pass.LastScored, Is.LessThanOrEqualTo(CrawlPathPass.Front * 49), "400 buildings, but at most 7 x 7 cells around each of the nearest");
		}

		[Test]
		public void TheNextGroupOfBuildingsServesWhenTheNearestOnesHaveNoCell()
		{
			// Eight buildings stand at a cliff. The ninth, farther back, is the only one with free ground beside it.
			var providers = Enumerable.Range(-4, 8).Select(y => new CrawlProviderCA(new(0, y, 1, 1), 0, false, false)).Append(new CrawlProviderCA(new(-10, 0, 1, 1), 0, false, false)).ToArray();
			var pass = Team(East(30), null, providers, false, Small);
			Run(pass, 28, (_, c) => c == new CPos(-7, 0));
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(-7, 0) }));
			Assert.That(pass.Window, Is.EqualTo(1));
		}

		[Test]
		public void AfterTheLastGroupTheSearchEnds()
		{
			var providers = Enumerable.Range(0, 40).Select(i => new CrawlProviderCA(new(-i / 8, i % 8, 1, 1), 0, false, false)).ToArray();
			var pass = Team(East(30), null, providers, false, Small);
			Run(pass, 28, (_, _) => false);
			Assert.That(pass.Path, Is.Empty);
			Assert.That(pass.Skipped, Is.EqualTo(new[] { 0 }));
			Assert.That(pass.WasCarried(0), Is.True, "it had buildings to stand beside, only no cell");
		}

		[Test]
		public void ASkippedPieceSaysWhetherAnythingCarriedIt()
		{
			var pass = Pass(East(30), null, Piece("stranger", 1, 1, 7), Small);
			Run(pass, 28, (_, _) => true);
			Assert.That(pass.Skipped, Is.EqualTo(new[] { 0 }));
			Assert.That(pass.WasCarried(0), Is.False);
		}

		[Test]
		public void AnExitStaysFree()
		{
			// The exit is 6,0: where the second piece would stand best.
			var pass = Pass(East(30), null, Small with { Exits = [new CVec(3, 0)] }, Small);
			Run(pass, 28, (_, _) => true);
			Assert.That(Cells(pass), Is.EqualTo(new[] { new CPos(3, 0), new CPos(6, -1) }));
		}

		[Test]
		public void AFinishedBuildingTradesPlacesInsteadOfANewPlan()
		{
			var late = Small with { Name = "late" };
			CrawlPlannedCA[] Trade(Func<int, bool> usable, params CrawlPlannedCA[] plan) => CrawlSpotsCA.Trade(plan, 1, Base, (_, _) => false, usable);

			var traded = Trade(_ => true, At(Small, 3, 0), At(late, 6, 0), At(Small, 9, 0));
			Assert.That(traded.Select(p => p.Piece.Name), Is.EqualTo(new[] { "late", "small", "small" }));
			Assert.That(traded.Select(p => p.Cell.X), Is.EqualTo(new[] { 3, 6, 9 }), "the spots stay where they are");
			Assert.That(Trade(_ => false, At(Small, 3, 0), At(late, 6, 0)), Is.Null, "no spot in reach");
			Assert.That(Trade(_ => true, At(late, 3, 0), At(Wide, 6, 0)), Is.Null, "too big for the nearer spot");

			var bigger = Trade(_ => true, At(Wide, 3, 0), At(late, 3, 3));
			Assert.That(bigger[0].Piece.Name, Is.EqualTo("late"));
			Assert.That(bigger[1].Piece.Kind, Is.EqualTo(CrawlKindCA.Filler), "the wide one does not fit there: the ground stays reserved");
		}

		[Test]
		public void ATradeEndsThePlanWhereNothingCarriesTheNextPiece()
		{
			var late = Small with { Name = "late" };

			// The small one ends two cells before the wide one did, so the next spot is out of its reach.
			var shorter = CrawlSpotsCA.Trade([At(Wide, 3, 0), At(late, 8, 0)], 1, Base, (_, _) => false, _ => true);
			Assert.That(shorter.Select(p => p.Piece.Name), Is.EqualTo(new[] { "late" }));

			var silent = CrawlSpotsCA.Trade([At(Small, 3, 0), At(late with { GivesArea = false }, 6, 0)], 1, Base, (_, _) => false, _ => true);
			Assert.That(silent, Has.Length.EqualTo(1), "it gives no build area");

			var ally = CrawlSpotsCA.Trade([At(Small, 3, 0), At(late with { Builder = 1 }, 6, 0)], 1, Base, (_, _) => false, _ => true);
			Assert.That(ally, Has.Length.EqualTo(1), "the ally's building does not carry the next piece without the lobby option");
		}
	}
}
