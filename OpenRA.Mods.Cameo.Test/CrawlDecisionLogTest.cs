#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Collections.Immutable;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-DECISION-LOG-01 WP2: the crawl provider. The static builders pin the record shapes (keys, seat, link); the live hooks run
	// against a recording sink through the seat-resolver seam (no World, no bot module needed).
	[TestFixture]
	public sealed class CrawlDecisionLogTest
	{
		static BaseBuilderQueueEvalCA.CrawlSearchStats Stats(BaseBuilderQueueEvalCA.CrawlOutcome outcome = BaseBuilderQueueEvalCA.CrawlOutcome.YieldBudget) =>
			new()
			{
				Outcome = outcome,
				Scanned = 128,
				Legal = 9,
				NonAdvancing = 4,
				RejectedPlace = 70,
				RejectedFar = 30,
				RejectedGap = 15,
				NextIndex = 128,
			};

		[Test]
		public void PickLineCarriesSeatLinkCellAndSearchCounters()
		{
			var line = CrawlDecisionLog.PickLine(3, 1500, "proc", new CPos(40, 41), new CPos(60, 61), 7, 450,
				Stats(BaseBuilderQueueEvalCA.CrawlOutcome.ProvenExhausted)).Build();

			Assert.That(line, Does.StartWith("{\"v\":1,\"kind\":\"decision\",\"t\":1500,\"module\":\"crawl\",\"seat\":3,"));
			Assert.That(line, Does.Contain("\"decision\":\"crawl_pick\""));
			Assert.That(line, Does.Contain("\"item\":\"proc\""));
			Assert.That(line, Does.Contain("\"link\":7"));
			Assert.That(line, Does.Contain("\"cx\":40,\"cy\":41"));
			Assert.That(line, Does.Contain("\"aim_x\":60,\"aim_y\":61"));
			Assert.That(line, Does.Contain("\"since_last_pick\":450"));
			Assert.That(line, Does.Contain("\"searched\":true"));
			Assert.That(line, Does.Contain("\"outcome\":\"ProvenExhausted\""));
			Assert.That(line, Does.Contain("\"scanned\":128,\"budget\":" + BaseBuilderQueueEvalCA.CrawlSearchBudget + ",\"legal\":9,\"not_forward\":4"));
			Assert.That(line, Does.Contain("\"refused_place\":70,\"refused_far\":30,\"refused_gap\":15"));
		}

		[Test]
		public void PickLineWithoutSearchSaysSingleCandidateAndNoCounters()
		{
			var line = CrawlDecisionLog.PickLine(0, 10, "proc", new CPos(1, 2), new CPos(3, 4), 1, -1, null).Build();

			Assert.That(line, Does.Contain("\"reason\":\"single_candidate\""));
			Assert.That(line, Does.Contain("\"searched\":false"));
			Assert.That(line, Does.Not.Contain("\"scanned\""));
			Assert.That(line, Does.Contain("\"since_last_pick\":-1"));
		}

		[Test]
		public void SinceLastPickIsMinusOneBeforeTheFirstPick()
		{
			Assert.That(CrawlDecisionLog.SinceLastPick(-1, 900), Is.EqualTo(-1));
			Assert.That(CrawlDecisionLog.SinceLastPick(600, 900), Is.EqualTo(300));
		}

		[Test]
		public void SearchYieldLineNamesTheOutcomeAndTheResumeCursor()
		{
			var line = CrawlDecisionLog.SearchYieldLine(2, 800, "proc", new CPos(5, 6), 128, 3, 1, Stats()).Build();

			Assert.That(line, Does.Contain("\"seat\":2"));
			Assert.That(line, Does.Contain("\"decision\":\"crawl_search_yield\",\"reason\":\"YieldBudget\""));
			Assert.That(line, Does.Contain("\"next_index\":128,\"blocked\":3,\"pending_revalidation\":1,\"parked\":false"));
		}

		[Test]
		public void NoForwardLineWritesBestCellOnlyWhenThereIsOne()
		{
			var stats = Stats(BaseBuilderQueueEvalCA.CrawlOutcome.ProvenExhausted);
			var with = CrawlDecisionLog.NoForwardLine(1, 900, "proc", new CPos(8, 9), new CPos(10, 11), new CPos(12, 13), stats).Build();
			var without = CrawlDecisionLog.NoForwardLine(1, 900, "proc", new CPos(8, 9), new CPos(10, 11), null, stats).Build();

			Assert.That(with, Does.Contain("\"decision\":\"crawl_no_forward_cell\""));
			Assert.That(with, Does.Contain("\"has_best\":true"));
			Assert.That(with, Does.Contain("\"best_x\":12,\"best_y\":13"));
			Assert.That(without, Does.Contain("\"has_best\":false"));
			Assert.That(without, Does.Not.Contain("best_x"));
			Assert.That(with, Does.Contain("\"placed_at_base_cell\":true"));
			Assert.That(with, Does.Contain("\"frontier_x\":10,\"frontier_y\":11"));
		}

		[Test]
		public void HoldLinesNameTheStateAndTheReason()
		{
			var held = CrawlDecisionLog.HoldLine(4, 1200, "proc", "held").Build();
			var released = CrawlDecisionLog.HoldLine(4, 1500, "proc", "released_by_watchdog").Build();

			Assert.That(held, Does.Contain("\"decision\":\"crawl_hold\",\"reason\":\"no_crawl_aim\",\"state\":\"held\""));
			Assert.That(released, Does.Contain("\"reason\":\"ready_watchdog_expired\",\"state\":\"released_by_watchdog\""));
			Assert.That(held, Does.Contain("\"seat\":4"));
		}

		[Test]
		public void OrderAndOutcomeShareTheLinkAndTheCell()
		{
			var order = CrawlDecisionLog.OrderLine(5, 2000, "proc", new CPos(7, 8), 12).Build();
			var accepted = CrawlDecisionLog.OutcomeLine(5, 2010, "proc", new CPos(7, 8), 12, true, 10).Build();
			var refused = CrawlDecisionLog.OutcomeLine(5, 2200, "proc", new CPos(7, 8), 12, false, 200).Build();

			Assert.That(order, Does.Contain("\"kind\":\"order\""));
			Assert.That(order, Does.Contain("\"order\":\"crawl_place\""));
			Assert.That(order, Does.Contain("\"link\":12,\"cx\":7,\"cy\":8"));
			Assert.That(accepted, Does.Contain("\"kind\":\"outcome\""));
			Assert.That(accepted, Does.Contain("\"result\":\"accepted\""));
			Assert.That(accepted, Does.Contain("\"link\":12"));
			Assert.That(accepted, Does.Contain("\"ticks_after_order\":10"));
			Assert.That(refused, Does.Contain("\"result\":\"refused\""));
			Assert.That(refused, Does.Contain("\"reason\":\"no_building_after_timeout\""));
		}

		[Test]
		public void HooksWriteNothingWhileTheSinkIsOff()
		{
			var hub = new CameoLogHub();
			var log = new CrawlDecisionLog(null, hub, () => 0);

			Assert.That(log.Active, Is.False);
			Assert.DoesNotThrow(() =>
			{
				log.Picked("proc", new CPos(1, 1), new CPos(2, 2), null, 100);
				log.SearchYield("proc", new CPos(2, 2), Stats(), 0, 0, 101);
				log.NoForwardCell("proc", new CPos(2, 2), new CPos(1, 1), null, Stats(), 102);
				log.Hold(1, "proc", 103);
				log.HoldReleased(1, "proc", 104);
				log.ClaimRefused("proc", 105);
				log.Placed(1, "proc", default, new CPos(1, 1), 106);
				log.PollOutcomes(400, (_, _, _) => false);
			});
		}

		[Test]
		public void PlacedLinksToTheLastPickOnTheSameCellAndMinusOneOtherwise()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 2);

			log.Picked("proc", new CPos(10, 10), new CPos(20, 20), null, 100);
			log.Placed(1, "proc", default, new CPos(10, 10), 101);
			log.Placed(1, "proc", default, new CPos(99, 99), 102);

			Assert.That(sink.Lines.Count, Is.EqualTo(3));
			Assert.That(sink.Lines[0], Does.Contain("\"decision\":\"crawl_pick\"").And.Contain("\"link\":1"));
			Assert.That(sink.Lines[1], Does.Contain("\"kind\":\"order\"").And.Contain("\"link\":1"));
			Assert.That(sink.Lines[2], Does.Contain("\"kind\":\"order\"").And.Contain("\"link\":-1"));
			foreach (var written in sink.Lines)
				Assert.That(written, Does.Contain("\"seat\":2"));
		}

		[Test]
		public void PollOutcomesAcceptsWhenTheBuildingStandsAndRefusesAfterTheTimeout()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 0);

			log.Placed(1, "proc", default, new CPos(1, 1), 100);
			log.Placed(2, "fact", default, new CPos(2, 2), 100);
			sink.Lines.Clear();

			// Tick 150: the proc stands, the fact does not and is still inside the window.
			log.PollOutcomes(150, (c, item, _) => c == new CPos(1, 1) && item == "proc");
			Assert.That(sink.Lines.Count, Is.EqualTo(1));
			Assert.That(sink.Lines[0], Does.Contain("\"result\":\"accepted\"").And.Contain("\"item\":\"proc\"").And.Contain("\"ticks_after_order\":50"));

			// Past the timeout the fact is refused, once.
			sink.Lines.Clear();
			log.PollOutcomes(100 + CrawlDecisionLog.OutcomeTimeoutTicks + 1, (_, _, _) => false);
			Assert.That(sink.Lines.Count, Is.EqualTo(1));
			Assert.That(sink.Lines[0], Does.Contain("\"result\":\"refused\"").And.Contain("\"item\":\"fact\""));

			sink.Lines.Clear();
			log.PollOutcomes(1000, (_, _, _) => false);
			Assert.That(sink.Lines, Is.Empty);
		}

		[Test]
		public void OutcomeHandsTheOrderedItemAndVariantsToTheStandsPredicate()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 0);
			var variants = ImmutableArray.Create("proc.b", "proc.c");

			log.Placed(1, "proc", variants, new CPos(5, 5), 100);

			string seenItem = null;
			ImmutableArray<string> seenVariants = default;
			log.PollOutcomes(110, (_, item, v) =>
			{
				seenItem = item;
				seenVariants = v;
				return false;
			});

			Assert.That(seenItem, Is.EqualTo("proc"));
			Assert.That(seenVariants, Is.EqualTo(variants));
		}

		[Test]
		public void OrderedBuildingMatchesTheItemOrOneOfItsVariantsOnly()
		{
			var variants = ImmutableArray.Create("proc.b");

			Assert.That(CrawlDecisionLog.IsOrderedBuilding("proc", "proc", default), Is.True);
			Assert.That(CrawlDecisionLog.IsOrderedBuilding("proc.b", "proc", variants), Is.True);
			Assert.That(CrawlDecisionLog.IsOrderedBuilding("silo", "proc", variants), Is.False, "another own building on the cell is not the ordered one");
			Assert.That(CrawlDecisionLog.IsOrderedBuilding("silo", "proc", default), Is.False);
			Assert.That(CrawlDecisionLog.IsOrderedBuilding("proc.b", "proc", ImmutableArray<string>.Empty), Is.False);
		}

		[Test]
		public void HoldIsWrittenOncePerItemAndQueueUntilReleased()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 0);

			log.Hold(7, "proc", 100);
			log.Hold(7, "proc", 125);
			log.Hold(7, "proc", 150);
			Assert.That(sink.Lines.Count, Is.EqualTo(1));

			log.HoldReleased(7, "proc", 175);
			log.Hold(7, "proc", 200);
			Assert.That(sink.Lines.Count, Is.EqualTo(3));
			Assert.That(sink.Lines[1], Does.Contain("\"state\":\"released_by_watchdog\""));
			Assert.That(sink.Lines[2], Does.Contain("\"state\":\"held\""));
		}

		[Test]
		public void TwoQueuesHoldingDoNotDropEachOthersDeduplication()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 0);

			// Queues 7 and 9 alternate every sweep: one line each, then silence.
			for (var tick = 100; tick < 400; tick += 25)
			{
				log.Hold(7, "proc", tick);
				log.Hold(9, "proc", tick);
			}

			Assert.That(sink.Lines.Count, Is.EqualTo(2));
		}

		[Test]
		public void PlacementEndsTheQueuesHoldSoALaterHoldOfTheSameItemIsWritten()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 0);

			log.Hold(7, "proc", 100);
			log.Placed(7, "proc", default, new CPos(3, 3), 150);
			log.Hold(7, "proc", 400);

			// held, order, held
			Assert.That(sink.Lines.Count, Is.EqualTo(3));
			Assert.That(sink.Lines[0], Does.Contain("\"state\":\"held\""));
			Assert.That(sink.Lines[1], Does.Contain("\"kind\":\"order\""));
			Assert.That(sink.Lines[2], Does.Contain("\"state\":\"held\""));
		}

		[Test]
		public void ClaimRefusalsAreCountedEveryTimeButWrittenOncePerStatePeriod()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 0);

			for (var tick = 0; tick < 100; tick += 10)
				log.ClaimRefused("proc", tick);

			Assert.That(sink.Lines.Count, Is.EqualTo(1));

			log.ClaimRefused("proc", BotDecisionLogSchema.StatePeriodTicks + 10);
			Assert.That(sink.Lines.Count, Is.EqualTo(2));
			Assert.That(sink.Lines[1], Does.Contain("\"refusals\":11"));
		}

#if CAMEO_DEV_LOGGING // the hub queues pre-install registrations in DEV builds only (release retains nothing)
		[Test]
		public void SourceRegistersWithTheHubAndReportsItsModuleId()
		{
			var hub = new CameoLogHub();
			var sink = new RecordingSink();
			var log = new CrawlDecisionLog(null, hub, () => 0);
			hub.InstallDecisions(sink);

			Assert.That(log.ModuleId, Is.EqualTo("crawl"));
			Assert.That(sink.Registered, Does.Contain(log));
		}

#endif

		// Test double: an enabled sink that keeps every committed line as text.
		sealed class RecordingSink : IBotDecisionSink
		{
			public readonly List<IBotDecisionSource> Registered = new();
			public readonly List<string> Lines = new();

			public bool Enabled => true;
			public void Register(IBotDecisionSource source) => Registered.Add(source);
			public void Commit(BotDecisionLine line) => Lines.Add(line.Build());
		}
	}
}
