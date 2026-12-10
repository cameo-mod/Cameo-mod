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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using Outcome = OpenRA.Mods.CA.Traits.BaseBuilderQueueEvalCA.CrawlOutcome;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-FIX-E C1 / X4 crawl_search_exhausted_why (PLAYTEST_20261209E_CRAWL_FIX_DESIGN_01/_02, Fable K1/K2). Log only: an exhausted forward search names why. The place split counts each
	// placement-test refusal by its first cause; it runs only in a DEV build while the crawl log is active, and it never changes the search's own counters, verdict or budget.
	[TestFixture]
	public sealed class CrawlSearchExhaustedWhyTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		[Test]
		public void ThePlaceRefusalClassIsTheFirstHitOfActorTerrainAndArea()
		{
			Assert.That(BaseBuilderQueueEvalCA.PlaceRefusalClass(true, true, true), Is.EqualTo(1), "an actor on the footprint wins");
			Assert.That(BaseBuilderQueueEvalCA.PlaceRefusalClass(false, true, true), Is.EqualTo(2), "then terrain or resource");
			Assert.That(BaseBuilderQueueEvalCA.PlaceRefusalClass(false, false, true), Is.EqualTo(3), "then not adjacent to buildable area");
			Assert.That(BaseBuilderQueueEvalCA.PlaceRefusalClass(false, false, false), Is.EqualTo(0), "none of the three");
		}

		[Test]
		public void SyntheticRefusalsOfEachClassGiveTheMatchingCounters()
		{
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			BaseBuilderQueueEvalCA.CountPlaceRefusal(stats, new CPos(5, 5), 1);
			BaseBuilderQueueEvalCA.CountPlaceRefusal(stats, new CPos(6, 5), 1);
			BaseBuilderQueueEvalCA.CountPlaceRefusal(stats, new CPos(7, 5), 2);
			BaseBuilderQueueEvalCA.CountPlaceRefusal(stats, new CPos(8, 5), 3);
			BaseBuilderQueueEvalCA.CountPlaceRefusal(stats, new CPos(9, 5), 0);
			BaseBuilderQueueEvalCA.CountPlaceRefusal(null, new CPos(9, 5), 1);

			Assert.That(stats.PlaceActor, Is.EqualTo(2));
			Assert.That(stats.PlaceTerrain, Is.EqualTo(1));
			Assert.That(stats.PlaceArea, Is.EqualTo(1));
			Assert.That(stats.PlaceOther, Is.EqualTo(1));
			Assert.That(stats.FirstRefusedPlace, Is.EqualTo(new CPos(5, 5)), "the first refused cell, nearest the aim in stream order");
			Assert.That(stats.RejectedPlace + stats.RejectedFar + stats.RejectedGap + stats.Scanned + stats.Legal, Is.EqualTo(0), "the split never touches the search's own counters");
		}

		// K1: the same search with and without the split (log on / log off) gives the same verdict, cell, cursor and counters; only the split fields differ.
		[Test]
		public void TheSearchCountersAndVerdictAreTheSameWithTheSplitOnOrOff()
		{
			var aim = new CPos(20, 10);
			var frontier = new[] { new CPos(10, 10) };
			var cells = Enumerable.Range(0, 30).Select(i => new CPos(10 + (i % 6), 4 + (i / 6))).OrderBy(c => (c - aim).LengthSquared).ToList();
			var legalSet = new HashSet<CPos> { cells[25], cells[27] };

			BaseBuilderQueueEvalCA.CrawlSearchStats Run(bool split)
			{
				var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
				BaseBuilderQueueEvalCA.AdvanceSearch(cells, 0, aim, BaseBuilderQueueEvalCA.FrontierDistanceSq(frontier, aim), true, 16,
					c =>
					{
						var ok = legalSet.Contains(c);
						if (!ok)
						{
							stats.RejectedPlace++;
							if (split)
								BaseBuilderQueueEvalCA.CountPlaceRefusal(stats, c, BaseBuilderQueueEvalCA.PlaceRefusalClass(c.X % 2 == 0, c.Y % 2 == 0, true));
						}

						return ok;
					},
					c => new[] { c }, stats);
				return stats;
			}

			var off = Run(false);
			var on = Run(true);
			Assert.That(on.Outcome, Is.EqualTo(off.Outcome));
			Assert.That(on.Cause, Is.EqualTo(off.Cause));
			Assert.That(on.Scanned, Is.EqualTo(off.Scanned));
			Assert.That(on.Legal, Is.EqualTo(off.Legal));
			Assert.That(on.NonAdvancing, Is.EqualTo(off.NonAdvancing));
			Assert.That(on.SkippedNonForward, Is.EqualTo(off.SkippedNonForward));
			Assert.That(on.NextIndex, Is.EqualTo(off.NextIndex));
			Assert.That(on.RejectedPlace, Is.EqualTo(off.RejectedPlace));
			Assert.That(on.FirstLegal, Is.EqualTo(off.FirstLegal));
			Assert.That(off.PlaceActor + off.PlaceTerrain + off.PlaceArea + off.PlaceOther, Is.EqualTo(0), "log off: no split");
			Assert.That(on.PlaceActor + on.PlaceTerrain + on.PlaceArea + on.PlaceOther, Is.EqualTo(on.RejectedPlace), "log on: every placement refusal is classified once");
		}

		[Test]
		public void TheRowWithoutExtrasIsTheMasterRow()
		{
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats { Outcome = Outcome.ProvenExhausted, Scanned = 81, RejectedPlace = 28, PlaceActor = 20 };
			var line = CrawlDecisionLog.NoForwardLine(4, 900, "nuke", new CPos(60, 61), new CPos(40, 41), null, stats).Build();

			Assert.That(line, Does.Contain("\"decision\":\"crawl_no_forward_cell\""));
			Assert.That(line, Does.Contain("\"refused_place\":28"));
			Assert.That(line, Does.Not.Contain("place_actor"), "release and log-off rows carry no X4 field");
			Assert.That(line, Does.Not.Contain("alt_link"));
		}

		[Test]
		public void TheRowWithExtrasNamesTheSplitTheGapRuleTheFootprintTheAlternativeAndTheFrontierAge()
		{
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats
			{
				Outcome = Outcome.ProvenExhausted,
				RejectedPlace = 28,
				RejectedGap = 3,
				PlaceActor = 10,
				PlaceTerrain = 15,
				PlaceArea = 2,
				PlaceOther = 1,
				GapCells = 2,
			};

			var line = CrawlDecisionLog.NoForwardLine(4, 900, "nuke", new CPos(60, 61), new CPos(40, 41), new CPos(41, 42), stats,
				new CrawlDecisionLog.ExhaustedExtras(6, "gtwr"), 450).Build();

			Assert.That(line, Does.Contain("\"place_actor\":10,\"place_terrain\":15,\"place_area\":2,\"place_other\":1"));
			Assert.That(line, Does.Contain("\"gap_rule\":\"own_building_gap\",\"gap_cells\":2"));
			Assert.That(line, Does.Contain("\"link_tiles\":6,\"alt_link\":\"gtwr\""));
			Assert.That(line, Does.Contain("\"frontier_age\":450"));

			var none = CrawlDecisionLog.NoForwardLine(4, 900, "nuke", new CPos(60, 61), new CPos(40, 41), null, new BaseBuilderQueueEvalCA.CrawlSearchStats(),
				new CrawlDecisionLog.ExhaustedExtras(4, null), -1).Build();
			Assert.That(none, Does.Contain("\"gap_rule\":\"none\""));
			Assert.That(none, Does.Contain("\"alt_link\":\"\""), "no alternative = empty");
			Assert.That(none, Does.Contain("\"frontier_age\":-1"));
		}

		[Test]
		public void TheGapRuleAndTheFrontierAgeAreFromFixedRules()
		{
			Assert.That(CrawlDecisionLog.GapRule(0), Is.EqualTo("none"));
			Assert.That(CrawlDecisionLog.GapRule(5), Is.EqualTo("own_building_gap"));
			Assert.That(CrawlDecisionLog.FrontierAge(-1, 500), Is.EqualTo(-1));
			Assert.That(CrawlDecisionLog.FrontierAge(200, 500), Is.EqualTo(300));
		}

		// K1: every extra query sits under the DEV define and behind the log's Active flag.
		[Test]
		public void TheSplitAndTheExtrasRunOnlyInADevBuildWhileTheLogIsActive()
		{
			var manager = Source(Dir + "BaseBuilderQueueManagerCA.cs");
			Assert.That(manager, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tvar placeSplit = baseBuilder.CrawlLog.Active;"));
			Assert.That(manager, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\t\t\tif (placeSplit && refusedBy == 1)\n\t\t\t\t\t\t\tBaseBuilderQueueEvalCA.CountPlaceRefusal(advanceStats, cell, CrawlPlaceRefusalClass("));
			Assert.That(manager, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\t\t\t\tif (baseBuilder.CrawlLog.Active)\n\t\t\t\t\t\t\t\texhaustedWhy = CrawlExhaustedExtras("));
			Assert.That(manager, Does.Contain("baseBuilder.CrawlLog.NoForwardCell(actorType, crawlAim.Value, anchor, toward.Location, searchStats, world.WorldTick, exhaustedWhy, afterProbe);"), "X6 (C4) adds after_probe, null with its row off");
			Assert.That(manager, Does.Contain("return admitted;"), "the lambda answers what the admission said");

			var dev = Source(Dir + "BaseBuilderQueueManagerCA.CrawlExhaustedWhy.cs");
			Assert.That(dev.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.LessThan(dev.IndexOf("partial class BaseBuilderQueueManagerCA", StringComparison.Ordinal)), "a release build compiles none of it");
			Assert.That(dev, Does.Contain("BaseBuilderQueueEvalCA.AdvancesFrontier(bi.Tiles(cell.Value), frontierTiles, aim)"), "the alternative must also be forward (the 25 legal-but-not-forward cases)");
			Assert.That(dev, Does.Contain("world.CanPlaceBuilding(cell.Value, item, bi, null)"));
		}
	}
}
