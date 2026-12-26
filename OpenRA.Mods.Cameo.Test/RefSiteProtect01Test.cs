#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// REF-SITE-PROTECT-01 (row ref_site_protect_01): the pure rules and source pins of the wiring.
	[TestFixture]
	public class RefSiteProtect01Test
	{
		const string Ca = "mods/CA/Traits/BotModules/";
		const string Cameo = "mods/Cameo/Traits/BotModules/";
		static readonly CVec Box0 = new(0, 0);
		static readonly CVec Box2 = new(2, 2);

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// A building of w x h tiles with its top-left at (x, y).
		static List<CPos> Tiles(int x, int y, int w, int h)
		{
			var tiles = new List<CPos>();
			for (var dy = 0; dy < h; dy++)
				for (var dx = 0; dx < w; dx++)
					tiles.Add(new CPos(x + dx, y + dy));

			return tiles;
		}

		[Test]
		public void TheLastLegalSiteIsKeptForTheRefinery()
		{
			// Game cf165f74: the power plant took 43,33, the one place the middle refinery could go. A 3x3 refinery, one legal site.
			var p = new RefSiteProtectCA();
			Assert.That(p.AddSites(new List<CPos> { new(43, 33) }, Box0, Box2), Is.True);
			Assert.That(p.Blocks(Tiles(43, 33, 2, 2), 100), Is.True, "on the site");
			Assert.That(p.Blocks(Tiles(45, 35, 2, 2), 100), Is.True, "one tile on its corner");
			Assert.That(p.Blocks(Tiles(46, 33, 2, 2), 100), Is.False, "next to it");
			Assert.That(p.Blocks(Tiles(41, 33, 2, 2), 100), Is.False, "ends one column before it");
			Assert.That(p.Checks, Is.EqualTo(4));
		}

		[Test]
		public void ABuildingMayTakeSomeSitesButNotAllOfThem()
		{
			var p = new RefSiteProtectCA();
			p.AddSites(new List<CPos> { new(40, 30), new(41, 30), new(50, 30) }, Box0, Box2);
			Assert.That(p.Blocks(Tiles(41, 31, 2, 2), 100), Is.False, "the site at 50,30 stays free");

			p.Clear();
			p.AddSites(new List<CPos> { new(40, 30), new(41, 30) }, Box0, Box2);
			Assert.That(p.Blocks(Tiles(41, 31, 2, 2), 100), Is.True, "it overlaps both");
			Assert.That(p.Blocks(Tiles(43, 30, 1, 1), 100), Is.False, "it takes only the second site");
			Assert.That(p.Blocks(Tiles(60, 60, 2, 2), 100), Is.False);
		}

		[Test]
		public void TwoOrdersCannotTakeTheLastTwoSites()
		{
			// Two legal sites far apart, A at 40,30 and B at 50,30. One building may go on A: B remains.
			var p = new RefSiteProtectCA();
			p.AddSites(new List<CPos> { new(40, 30), new(50, 30) }, Box0, Box2);
			Assert.That(p.Blocks(Tiles(40, 30, 2, 2), 100), Is.False);
			p.NoteOrder(new CPos(40, 30), new CPos(41, 31), 100);

			// The second building, in the same tick and on the same cached list: A is under an order, so B is the last site.
			Assert.That(p.Blocks(Tiles(50, 30, 2, 2), 100), Is.True);
			Assert.That(p.Blocks(Tiles(60, 30, 2, 2), 100), Is.False, "elsewhere is fine");

			// The order is kept across a refresh of the fields and ends by age.
			p.Clear();
			p.AddSites(new List<CPos> { new(40, 30), new(50, 30) }, Box0, Box2);
			Assert.That(p.Blocks(Tiles(50, 30, 2, 2), 99 + RefSiteProtectCA.IntentTicks), Is.True);
			Assert.That(p.Blocks(Tiles(50, 30, 2, 2), 100 + RefSiteProtectCA.IntentTicks), Is.False, "released: by then the flush owner has rescanned");

			// Both sites already under orders: the next building is not the cause and is not refused.
			p.NoteOrder(new CPos(40, 30), new CPos(41, 31), 1000);
			p.NoteOrder(new CPos(50, 30), new CPos(51, 31), 1000);
			Assert.That(p.Blocks(Tiles(42, 32, 2, 2), 1000), Is.False);

			for (var i = 0; i < RefSiteProtectCA.MaxIntents + 5; i++)
				p.NoteOrder(new CPos(0, 0), new CPos(1, 1), 2000);

			Assert.That(p.Intents, Is.EqualTo(RefSiteProtectCA.MaxIntents), "bounded");
		}

		[Test]
		public void WithoutASiteListTheGapRingsStayFree()
		{
			var p = new RefSiteProtectCA();
			p.AddZone(new HashSet<CPos> { new(10, 10), new(11, 10) }, new HashSet<CPos> { new(12, 10) });
			Assert.That(p.Blocks(Tiles(12, 10, 2, 2), 100), Is.True, "on the second ring");
			Assert.That(p.Blocks(Tiles(13, 10, 2, 2), 100), Is.False, "outside both rings");
			p.AddZone(null, null);
			Assert.That(p.Fields, Is.EqualTo(1));
		}

		[Test]
		public void TheListingIsBounded()
		{
			var p = new RefSiteProtectCA();
			Assert.That(p.IsEmpty, Is.True);
			Assert.That(p.Blocks(Tiles(43, 33, 2, 2), 100), Is.False, "nothing waits = nothing is protected (the exits: refinery placed, field no longer reached)");
			Assert.That(p.AddSites(new List<CPos>(), Box0, Box2), Is.False, "an empty list: the caller falls back to the rings");

			var many = new List<CPos>();
			for (var i = 0; i <= RefSiteProtectCA.MaxSites; i++)
				many.Add(new CPos(40 + i, 30));

			Assert.That(p.AddSites(many, Box0, Box2), Is.False, "more sites than the bound = plenty, not listed");
			Assert.That(p.IsEmpty, Is.True);

			p.AddSites(new List<CPos> { new(40, 30), new(70, 30) }, Box0, Box2);
			p.AddSites(new List<CPos> { new(43, 33) }, Box0, Box2);
			Assert.That(p.Fields, Is.EqualTo(2));
			Assert.That(p.Sites, Is.EqualTo(3));
			Assert.That(p.Blocks(Tiles(43, 33, 2, 2), 100), Is.True, "the second field's only site");
			p.Clear();
			Assert.That(p.IsEmpty, Is.True);
		}

		[Test]
		public void NoWaitingFieldIsSkipped()
		{
			// Six waiting fields, each with one best site: the fifth and the sixth are protected like the first.
			var p = new RefSiteProtectCA();
			for (var i = 0; i < 6; i++)
				p.AddSites(new List<CPos> { new(20 * i, 30) }, Box0, Box2);

			Assert.That(p.Fields, Is.EqualTo(6));
			Assert.That(p.Blocks(Tiles(80, 30, 2, 2), 100), Is.True, "the fifth field");
			Assert.That(p.Blocks(Tiles(100, 31, 2, 2), 100), Is.True, "the sixth field");
			Assert.That(Source(Cameo + "ExpansionPlannerBotModule.RefSiteProtect01.cs"), Does.Not.Contain("into.Fields <"), "no cap on the listing");
		}

		[Test]
		public void TheExitIsPerItemOncePerWindowAndCountsNoRefusal()
		{
			// Two ready power plants, "a" and "b". a's complete whole-area search found no cell: a alone runs unprotected, and its next search decides.
			var w = new RefSiteWaivers<string>();
			Assert.That(w.Waived("a", 100), Is.False);
			Assert.That(w.TryWaive("a", 100), Is.True);
			Assert.That(w.Waived("a", 100), Is.True);
			Assert.That(w.Waived("b", 100), Is.False, "the waiver is a's alone, not the type's");
			Assert.That(w.Waived("a", 99 + RefSiteWaivers<string>.WaiverTicks), Is.True);
			Assert.That(w.Waived("a", 100 + RefSiteWaivers<string>.WaiverTicks), Is.False, "bounded");

			// The second complete search with no cell (unprotected this time): no new waiver, so the caller reaches its failure path. No ready item waits for good.
			Assert.That(w.TryWaive("a", 180), Is.False);
			Assert.That(w.TryWaive("a", 99 + RefSiteWaivers<string>.RegrantTicks), Is.False);
			Assert.That(w.TryWaive("a", 100 + RefSiteWaivers<string>.RegrantTicks), Is.True, "a new window");
			Assert.That(w.TryWaive("b", 180), Is.True, "b has its own");

			for (var i = 0; i < 200; i++)
				w.TryWaive("x" + i, 5000);

			Assert.That(w.Count, Is.LessThanOrEqualTo(2 * RefSiteWaivers<string>.MaxItems), "bounded");
		}

		[Test]
		public void TheThirdRefusalAtTheIssuePointIsTheWaiver()
		{
			// A variant or a preferred defence whose actual footprint is refused at the issue point while its searches keep offering the cell.
			var w = new RefSiteWaivers<string>();
			Assert.That(w.Strike("a", 100), Is.False);
			Assert.That(w.Strike("b", 100), Is.False, "counted per item");
			Assert.That(w.Strike("a", 101), Is.False);
			Assert.That(w.Strike("a", 102), Is.True);
			Assert.That(w.TryWaive("a", 102), Is.True);
			Assert.That(w.Strike("a", 400), Is.False, "the count starts again after a waiver");

			var part = Source(Ca + "BaseBuilderBotModuleCA.RefSiteProtect01.cs");
			Assert.That(part, Does.Contain("if (item == null || Info.RefineryTypes.Contains(item.Item) || !RefSiteProtected(placed, topLeft))\n\t\t\t\treturn false;"), "the actor actually placed; a refinery item is never refused, whatever its variant is called");
			Assert.That(part, Does.Contain("if (!refSiteWaivers.Strike(item, now) || !refSiteWaivers.TryWaive(item, now))\n\t\t\t{\n\t\t\t\tRefSiteTouchRow(\"veto\", item, placed, topLeft);\n\t\t\t\treturn true;\n\t\t\t}\n\n\t\t\tRefSiteWaiverRow(item, \"issue_point\");\n\t\t\treturn false;"), "refused until the third strike; MATCH_LOG_ROWS_02 added only the DEV row");

			var qm = Source(Ca + "BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(qm, Does.Contain("if (plugInfo == null && baseBuilder.RefSiteFinalVeto(currentBuilding, CrawlVariant(actorInfo, actorVariant), location.Value))\n\t\t\t\t\treturn false;"));
			Assert.That(qm, Does.Contain("baseBuilder.NoteRefSiteOrder(currentBuilding, CrawlVariant(actorInfo, actorVariant), location.Value);"), "the order takes the ground of the actual footprint");
		}

		[Test]
		public void TheRuleIsReadThroughTheOnePlacementMask()
		{
			var bb = Source(Ca + "BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("&& (refinerySearch.Masked(ai, topLeft) || RefSiteProtected(ai, topLeft));"));
			var part = Source(Ca + "BaseBuilderBotModuleCA.RefSiteProtect01.cs");
			Assert.That(part, Does.Contain("if (!RefSiteProtectArmed || building == null || Info.RefineryTypes.Contains(building.Name))\n\t\t\t\treturn false;"), "row off = build 3; a refinery is never refused");
			Assert.That(part, Does.Contain("Info.RefSiteProtect01 && RefineryFirstArmed && PlaceAnywhereArmed && !ablateRefSiteProtect.Off(player, AblationIds.RefSiteProtect01);"), "no exit without the whole-area search");
			Assert.That(part, Does.Contain("if (allowWaiver && refSiteAskTick == now && refSiteAsking != null && refSiteWaivers.Waived(refSiteAsking, now))\n\t\t\t\treturn false;"), "a refusal belongs to the ready item being placed");

			var planner = Source(Cameo + "ExpansionPlannerBotModule.RefSiteProtect01.cs");
			Assert.That(planner, Does.Contain("&& DemandVerdict(a) == RefineryDemand.Verdict.Demand && RefineryFirstOpen(a, tick);"), "every field in demand without an own refinery standing or on the way, not only crawl-reached ones");
			Assert.That(planner, Does.Contain("flushSites.LegalCells(key, refSiteLegal);"), "the sites are the flush owner's: no map of its own");
			Assert.That(planner, Does.Contain("RefSiteProtectRow(zone, key, verdict, 0, default);\n\t\t\t\treturn;"), "tested and refused = no mask, but the DEV row shows it");
			Assert.That(planner, Does.Contain("REF-SITE-PROTECT zone {zone} verdict {verdict} candidates {stats.Candidates} tested {stats.Tested} protect {protect}"));
			var flush = Source(Cameo + "ExpansionPlannerBotModule.RefineryFlush.cs");
			var first = flush.IndexOf("if (RefSiteDemandFirst)", StringComparison.Ordinal);
			var rest = flush.IndexOf("for (var a = 0; a < anchorFieldIds.Length; a++)\n\t\t\t\tbudget -= FlushPrepareAndStepClaim(anchorFieldIds[a], buildingTiles, budget);", StringComparison.Ordinal);
			Assert.That(first, Is.GreaterThanOrEqualTo(0));
			Assert.That(rest, Is.GreaterThan(first), "a field in demand gets its scan before the fields without demand");
			Assert.That(flush.IndexOf("if (Target is FieldScore target)", StringComparison.Ordinal), Is.GreaterThan(first), "and before the crawl target");

			var info = new BaseBuilderBotModuleCAInfo();
			Assert.That(info.RefSiteProtect01, Is.False);
			Assert.That(AblationIds.RefSiteProtect01, Is.EqualTo("ref_site_protect_01"));
		}

		[Test]
		public void TheExitSitsOnlyWhereTheWholeAreaSearchEndedWithNoCell()
		{
			var qm = Source(Ca + "BotModuleLogic/BaseBuilderQueueManagerCA.cs");

			// Not in the unfinished pass (search_continues returns before it), not at a plain null location: inside the "complete, no cell" branch, straight after its row.
			Assert.That(qm, Does.Contain("PlaceAnywhereLog(\"no_legal_cell\", currentBuilding.Item, null, false);\n\n\t\t\t\t\t// REF-SITE-PROTECT-01"));
			Assert.That(qm, Does.Contain("if (baseBuilder.RefSiteProtectWaive(currentBuilding))\n\t\t\t\t\t{\n\t\t\t\t\t\tKeepPendingAnywhere(queue, currentBuilding, type);"), "the item keeps its pending Ready state");
			Assert.That(qm.Split("RefSiteProtectWaive(").Length - 1, Is.EqualTo(1), "one exit");
			var continues = qm.IndexOf("PlaceAnywhereLog(\"search_continues\", currentBuilding.Item, null, false);", StringComparison.Ordinal);
			var waive = qm.IndexOf("baseBuilder.RefSiteProtectWaive(currentBuilding)", StringComparison.Ordinal);
			var cancel = qm.IndexOf("CancelFragileRear(bot, queue, currentBuilding);", StringComparison.Ordinal);
			Assert.That(cancel, Is.GreaterThan(continues).And.LessThan(waive), "an exhausted fragile search cancels before the ordinary waiver");
			Assert.That(qm, Does.Contain("if (FragileRearHandles(currentBuilding))\n\t\t\t\t\t{\n\t\t\t\t\t\tif (FragileRearHolding(currentBuilding))\n\t\t\t\t\t\t\tKeepPendingAnywhere(queue, currentBuilding, type);\n\t\t\t\t\t\telse\n\t\t\t\t\t\t\tCancelFragileRear(bot, queue, currentBuilding);\n\n\t\t\t\t\t\treturn false;"));
			var veto = qm.IndexOf("if (location == null && defenseMaskActive && defenseCrawlRejected)\n\t\t\t\treturn false;", StringComparison.Ordinal);
			Assert.That(continues, Is.GreaterThanOrEqualTo(0));
			Assert.That(waive, Is.GreaterThan(continues));
			Assert.That(veto, Is.GreaterThan(waive), "the defence veto and its return are untouched");

			Assert.That(qm, Does.Contain("baseBuilder.RefSiteAsk(currentBuilding);"));
		}
	}
}
