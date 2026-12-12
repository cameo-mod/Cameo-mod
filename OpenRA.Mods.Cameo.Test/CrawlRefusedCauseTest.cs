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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL FULL COMMIT S1-b (CRAWL_FULL_COMMIT_CODE_CHECKLIST_02, C6). Log only: crawl_pick, crawl_search_yield and crawl_no_forward_cell name the refused cells by cause. The split runs
	// only in a DEV build while the crawl log is active; it never changes the search's own counters.
	[TestFixture]
	public sealed class CrawlRefusedCauseTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		[Test]
		public void AnOccupantIsNamedByItsOwnerFirstHitWins()
		{
			Assert.That(CrawlRefusedCause.OfOccupant(true, false, false), Is.EqualTo(CrawlRefusedCause.Own));
			Assert.That(CrawlRefusedCause.OfOccupant(true, true, true), Is.EqualTo(CrawlRefusedCause.Own));
			Assert.That(CrawlRefusedCause.OfOccupant(false, true, false), Is.EqualTo(CrawlRefusedCause.Ally));
			Assert.That(CrawlRefusedCause.OfOccupant(false, false, true), Is.EqualTo(CrawlRefusedCause.Enemy));
			Assert.That(CrawlRefusedCause.OfOccupant(false, false, false), Is.EqualTo(CrawlRefusedCause.Neutral), "a tree, rock or civilian building");
		}

		[Test]
		public void TheGroundIsResourceTerrainAreaOrOther()
		{
			Assert.That(CrawlRefusedCause.OfGround(true, true, true), Is.EqualTo(CrawlRefusedCause.Resource));
			Assert.That(CrawlRefusedCause.OfGround(true, false, true), Is.EqualTo(CrawlRefusedCause.Terrain));
			Assert.That(CrawlRefusedCause.OfGround(false, true, true), Is.EqualTo(CrawlRefusedCause.Area), "a resource under a tile the terrain test accepts is not the cause");
			Assert.That(CrawlRefusedCause.OfGround(false, false, false), Is.EqualTo(CrawlRefusedCause.Other));
		}

		[Test]
		public void EachRefusedCellIsCountedOnceAndTheSearchCountersAreUntouched()
		{
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats { RefusedCauses = new int[CrawlRefusedCause.Kinds] };
			for (var cause = 0; cause < CrawlRefusedCause.Kinds; cause++)
				CrawlRefusedCause.Count(stats, cause);

			CrawlRefusedCause.Count(stats, CrawlRefusedCause.Ally);
			CrawlRefusedCause.Count(stats, 99);
			CrawlRefusedCause.Count(stats, -1);

			var sum = 0;
			foreach (var c in stats.RefusedCauses)
				sum += c;

			Assert.That(sum, Is.EqualTo(CrawlRefusedCause.Kinds + 3));
			Assert.That(stats.RefusedCauses[CrawlRefusedCause.Ally], Is.EqualTo(2));
			Assert.That(stats.RefusedCauses[CrawlRefusedCause.Other], Is.EqualTo(3), "an unknown cause is other");
			Assert.That(stats.RejectedPlace + stats.RejectedFar + stats.RejectedGap + stats.Scanned + stats.Legal, Is.EqualTo(0));

			var off = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			CrawlRefusedCause.Count(off, CrawlRefusedCause.Own);
			CrawlRefusedCause.Count(null, CrawlRefusedCause.Own);
			Assert.That(off.RefusedCauses, Is.Null, "release and log off: no counts, no array");
		}

		[Test]
		public void TheRowCarriesTheCausesAndTheyAddUpToTheRefusedCells()
		{
			var causes = new int[CrawlRefusedCause.Kinds];
			causes[CrawlRefusedCause.Own] = 10;
			causes[CrawlRefusedCause.Ally] = 30;
			causes[CrawlRefusedCause.Enemy] = 1;
			causes[CrawlRefusedCause.Neutral] = 5;
			causes[CrawlRefusedCause.Terrain] = 12;
			causes[CrawlRefusedCause.Resource] = 8;
			causes[CrawlRefusedCause.Area] = 3;
			causes[CrawlRefusedCause.Other] = 1;
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats { RejectedPlace = 70, RejectedFar = 30, RejectedGap = 15, RefusedCauses = causes };

			var pick = CrawlDecisionLog.PickLine(3, 1500, "proc", new CPos(40, 41), new CPos(60, 61), 7, 450, stats).Build();
			Assert.That(pick, Does.Contain("\"refused_place\":70,\"refused_far\":30,\"refused_gap\":15,\"refused_own\":10,\"refused_ally\":30,\"refused_enemy\":1,\"refused_neutral\":5,"
				+ "\"refused_terrain\":12,\"refused_resource\":8,\"refused_spacing\":15,\"refused_area\":33,\"refused_other\":1"));
			Assert.That(10 + 30 + 1 + 5 + 12 + 8 + 15 + 33 + 1, Is.EqualTo(stats.RejectedPlace + stats.RejectedFar + stats.RejectedGap));

			var none = CrawlDecisionLog.NoForwardLine(4, 900, "nuke", new CPos(60, 61), new CPos(40, 41), null, stats).Build();
			Assert.That(none, Does.Contain("\"refused_ally\":30"));
		}

		[Test]
		public void ARowWithoutTheSplitIsTheMasterRow()
		{
			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats { RejectedPlace = 70, RejectedFar = 30, RejectedGap = 15 };
			var pick = CrawlDecisionLog.PickLine(3, 1500, "proc", new CPos(40, 41), new CPos(60, 61), 7, 450, stats).Build();
			Assert.That(pick, Does.Contain("\"refused_place\":70,\"refused_far\":30,\"refused_gap\":15"));
			Assert.That(pick, Does.Not.Contain("refused_own"));
			Assert.That(CrawlDecisionLog.PickLine(0, 10, "proc", new CPos(1, 2), new CPos(3, 4), 1, -1, null).Build(), Does.Not.Contain("refused_"));
		}

		[Test]
		public void TheSplitRunsOnlyInADevBuildWhileTheLogIsActive()
		{
			var manager = Source(Dir + "BaseBuilderQueueManagerCA.cs");
			Assert.That(manager, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tvar placeSplit = baseBuilder.CrawlLog.Active;\n\t\t\t\tif (placeSplit)\n\t\t\t\t{\n\t\t\t\t\tadvanceStats.GapCells = gap;\n"
				+ "\t\t\t\t\tadvanceStats.RefusedCauses = new int[CrawlRefusedCause.Kinds];"));
			Assert.That(manager, Does.Contain("\t\t\t\t\t\tif (placeSplit && refusedBy == 1)\n\t\t\t\t\t\t\tCrawlRefusedCause.Count(advanceStats, CrawlRefusedCauseOf(cell, actorInfo, bi, producer, distanceToBaseIsImportant));\n#endif"));
			Assert.That(manager.Split("RefusedCauses").Length - 1, Is.EqualTo(1), "one writer of the counts array");

			var dev = Source(Dir + "BaseBuilderQueueManagerCA.CrawlExhaustedWhy.cs");
			Assert.That(dev, Does.Contain("int CrawlRefusedCauseOf("));
			Assert.That(dev.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.LessThan(dev.IndexOf("partial class BaseBuilderQueueManagerCA", StringComparison.Ordinal)), "a release build compiles none of it");

			var pure = Source(Dir + "CrawlRefusedCause.cs");
			Assert.That(pure, Does.Not.Contain("world.").And.Not.Contain("Actor "), "the classifier is pure");
		}
	}
}
