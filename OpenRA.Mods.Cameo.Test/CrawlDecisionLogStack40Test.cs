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
using System.Collections.Immutable;
using System.IO;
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

		// ---- CRAWL-FIX-C6 slice 0: crawl_link_wait (log only; design CRAWL_FIX_C6_DESIGN_01 sha 8d2c5ba1, Fable PASS 4cdd89ef) ----

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void LinkWaitOutcomeFirstMatchOrderIsPinned()
		{
			// the link itself wins over everything
			Assert.That(CrawlDecisionLog.LinkWaitOutcome("ra1_powerplant", true, "ra1_powerplant", "fix", "pbox"), Is.EqualTo("started"));
			// the type already in production explains why the want was not offered, before who took the lane
			Assert.That(CrawlDecisionLog.LinkWaitOutcome("ra1_powerplant", true, "fix", "fix", "pbox"), Is.EqualTo("in_production"));
			Assert.That(CrawlDecisionLog.LinkWaitOutcome("ra1_powerplant", true, null, null, null), Is.EqualTo("in_production"));
			// who took the lane
			Assert.That(CrawlDecisionLog.LinkWaitOutcome("ra1_powerplant", false, "fix", "fix", "pbox"), Is.EqualTo("lane_taken_by_mcv_prerequisite"));
			Assert.That(CrawlDecisionLog.LinkWaitOutcome("ra1_powerplant", false, "pbox", "fix", "pbox"), Is.EqualTo("lane_taken_by_front_defence"));
			Assert.That(CrawlDecisionLog.LinkWaitOutcome("ra1_powerplant", false, "dome", "fix", "pbox"), Is.EqualTo("lane_taken_by_other"));
			Assert.That(CrawlDecisionLog.LinkWaitOutcome("ra1_powerplant", false, "dome", null, null), Is.EqualTo("lane_taken_by_other"));
			// nothing started
			Assert.That(CrawlDecisionLog.LinkWaitOutcome("ra1_powerplant", false, null, "fix", "pbox"), Is.EqualTo("nothing_started"));
		}

		[Test]
		public void LinkWaitCadenceIsChangeOrSixHundredTicks()
		{
			Assert.That(CrawlDecisionLog.LinkWaitRepeatTicks, Is.EqualTo(600));
			Assert.That(CrawlDecisionLog.LinkWaitDue(null, null, int.MinValue / 2, "nothing_started", null, 10), Is.True, "the first row");
			Assert.That(CrawlDecisionLog.LinkWaitDue("lane_taken_by_other", "dome", 100, "lane_taken_by_other", "dome", 699), Is.False, "same pair inside 600 ticks");
			Assert.That(CrawlDecisionLog.LinkWaitDue("lane_taken_by_other", "dome", 100, "lane_taken_by_other", "dome", 700), Is.True, "same pair again after 600");
			Assert.That(CrawlDecisionLog.LinkWaitDue("lane_taken_by_other", "dome", 100, "lane_taken_by_other", "fix", 101), Is.True, "another chosen item");
			Assert.That(CrawlDecisionLog.LinkWaitDue("lane_taken_by_other", "dome", 100, "in_production", "dome", 101), Is.True, "another outcome");
		}

		[Test]
		public void LinkWaitLineNamesTheOutcomeTheWaitAgeAndWhoTookTheLane()
		{
			var line = CrawlDecisionLog.LinkWaitLine(3, 5986, "ra1_powerplant", "lane_taken_by_mcv_prerequisite", 582, "ra1_allies_servicedepot", "S2ExpansionRefinery", 13000, 300, 898).Build();

			Assert.That(line, Does.StartWith("{\"v\":1,\"kind\":\"decision\",\"t\":5986,\"module\":\"crawl\",\"seat\":3,"));
			Assert.That(line, Does.Contain("\"decision\":\"crawl_link_wait\",\"reason\":\"lane_taken_by_mcv_prerequisite\",\"item\":\"ra1_powerplant\""));
			Assert.That(line, Does.Contain("\"age\":582"));
			Assert.That(line, Does.Contain("\"chosen\":\"ra1_allies_servicedepot\",\"chosen_stage\":\"S2ExpansionRefinery\""));
			Assert.That(line, Does.Contain("\"bank\":13000,\"link_cost\":300,\"since_last_pick\":898"));
		}

		[Test]
		public void LinkWaitWritesNothingWhileTheSinkIsOff()
		{
			var log = new CrawlDecisionLog(null, new CameoLogHub(), () => 0);

			Assert.DoesNotThrow(() => log.LinkWait("ra1_powerplant", "lane_taken_by_other", "dome", "S3Opening", 100, 300, 50));
		}

		[Test]
		public void LinkWaitRowsFollowTheLaneAndTheStartedRowClosesTheWait()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 3);

			log.LinkWait("pp", "lane_taken_by_other", "dome", "S5CoreOnce", 13000, 300, 100);
			Assert.That(sink.Lines.Count, Is.EqualTo(1));
			Assert.That(sink.Lines[0], Does.Contain("\"age\":0"));

			log.LinkWait("pp", "lane_taken_by_other", "dome", "S5CoreOnce", 13000, 300, 200);
			Assert.That(sink.Lines.Count, Is.EqualTo(1), "the same pair inside 600 ticks is not written again");

			log.LinkWait("pp", "lane_taken_by_mcv_prerequisite", "fix", "S2ExpansionRefinery", 13000, 300, 300);
			Assert.That(sink.Lines.Count, Is.EqualTo(2));
			Assert.That(sink.Lines[1], Does.Contain("\"age\":200"));

			log.LinkWait("pp", "lane_taken_by_mcv_prerequisite", "fix", "S2ExpansionRefinery", 13000, 300, 900);
			Assert.That(sink.Lines.Count, Is.EqualTo(3), "the same pair again after 600 ticks");
			Assert.That(sink.Lines[2], Does.Contain("\"age\":800"));

			log.LinkWait("pp", "started", "pp", "S2ExpansionRefinery", 13000, 300, 950);
			Assert.That(sink.Lines.Count, Is.EqualTo(4));
			Assert.That(sink.Lines[3], Does.Contain("\"reason\":\"started\"").And.Contain("\"age\":850"));

			// the next wait is a new one: age restarts at the first sweep that sees the link published again
			log.LinkWait("pp", "nothing_started", null, null, 13000, 300, 1000);
			Assert.That(sink.Lines.Count, Is.EqualTo(5));
			Assert.That(sink.Lines[4], Does.Contain("\"age\":0"));
		}

		[Test]
		public void LinkWaitThatStartsAtFirstSightWritesNoRowAndAPickRestartsTheAge()
		{
			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 0);

			log.LinkWait("pp", "started", "pp", "S2ExpansionRefinery", 0, 300, 10);
			Assert.That(sink.Lines, Is.Empty, "started at first sight: no wait to close");

			log.LinkWait("pp", "lane_taken_by_other", "dome", "S5CoreOnce", 0, 300, 100);
			log.Picked("pp", new CPos(1, 1), new CPos(2, 2), null, 120);
			log.LinkWait("pp", "nothing_started", null, null, 0, 300, 130);

			Assert.That(sink.Lines[^1], Does.Contain("\"decision\":\"crawl_link_wait\"").And.Contain("\"age\":0"), "a pick ended the wait");
		}

		[Test]
		public void LinkWaitWhileTheLinkIsUnpublishedNamesTheLastLinkItemAndSkipsTheLinkTypeItself()
		{
			Assert.That(CrawlDecisionLog.LinkUnpublished, Is.EqualTo("link_unpublished"));
			Assert.That(CrawlDecisionLog.LinkWaitOutcomeUnpublished("pp", "dome"), Is.EqualTo("link_unpublished"), "another item took the lane (the playtest C t=5114 radar dome)");
			Assert.That(CrawlDecisionLog.LinkWaitOutcomeUnpublished("pp", null), Is.EqualTo("link_unpublished"), "the lane stayed empty");
			Assert.That(CrawlDecisionLog.LinkWaitOutcomeUnpublished("pp", "pp"), Is.Null, "the link type itself is an ordinary start, no row");

			var sink = new RecordingSink();
			var hub = new CameoLogHub();
			hub.InstallDecisions(sink);
			var log = new CrawlDecisionLog(null, hub, () => 3);
			Assert.That(log.LastLinkItem, Is.Null);

			log.LinkWait("pp", "lane_taken_by_other", "dome", "S5CoreOnce", 100, 300, 50);
			Assert.That(log.LastLinkItem, Is.EqualTo("pp"), "the last published link item is kept for the unpublished rows");

			log.LinkWait(log.LastLinkItem, CrawlDecisionLog.LinkUnpublished, "dome", "S5CoreOnce", 0, 300, 5114);
			Assert.That(sink.Lines[^1], Does.Contain("\"reason\":\"link_unpublished\"").And.Contain("\"item\":\"pp\"").And.Contain("\"chosen\":\"dome\""));
		}

		[Test]
		public void LinkWaitObserverIsLogOnlyAndSitsAfterEveryPlannerChoice()
		{
			var src = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(src, @"CrawlLinkWaitObserved\(").Count, Is.EqualTo(4), "the definition and the three call sites");

			// Hard-floor no-start cleanup now precedes the first two observer calls; all three placements remain checked. Only the DEV-only TechDecision log may stand before the cleanup.
			Assert.That(src, Does.Contain("if (!QueueBusyOn)\n\t\t\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\t\t\tTechDecision(queue, snapshot, BaseBuildStage.None, null, null);\n#endif\n\t\t\t\t\tbaseBuilder.HardFloorNoStart(queue);\n\t\t\t\t\tCrawlLinkWaitObserved(queue, buildable, law, null, null, snapshot.Bank);\n\t\t\t\t\treturn false;"));
			Assert.That(src, Does.Contain("QueueBusyLogEmpty(queue, buildable, snapshot);\n#if CAMEO_DEV_LOGGING\n\t\t\t\t\tTechDecision(queue, snapshot, BaseBuildStage.None, null, null);\n#endif\n\t\t\t\t\tbaseBuilder.HardFloorNoStart(queue);\n\t\t\t\t\tCrawlLinkWaitObserved(queue, buildable, law, null, null, snapshot.Bank);\n\t\t\t\t\treturn false;"));
			Assert.That(src, Does.Contain("CrawlLinkWaitObserved(queue, buildable, law, pickName, pickStage, snapshot.Bank);\n\t\t\tvar item = world.Map.Rules.Actors[pickName];"));
			Assert.That(src.IndexOf("BaseBuildPlanCA.Plan(", StringComparison.Ordinal), Is.LessThan(src.IndexOf("CrawlLinkWaitObserved(queue, buildable, law, pickName", StringComparison.Ordinal)), "after the planner chose");
			Assert.That(src.IndexOf("CrawlLinkWaitObserved(queue, buildable, law, pickName", StringComparison.Ordinal), Is.LessThan(src.IndexOf("if (!AdmitPlanned(bot, queue, item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))", StringComparison.Ordinal)), "before the start's side effects");

			// the observer: the log's Active flag is its first test, and it neither draws randoms nor issues or queues orders
			var start = src.IndexOf("void CrawlLinkWaitObserved(", StringComparison.Ordinal);
			var end = src.IndexOf("// Step 0. Bank and in-flight counts", StringComparison.Ordinal);
			var body = src.Substring(start, end - start);
			Assert.That(body, Does.Contain("if (law == null || !baseBuilder.CrawlLog.Active)\n\t\t\t\treturn;\n\n\t\t\tvar published = law.WantedLinkBuilding;"));
			Assert.That(body, Does.Contain("var link = published ?? (law.CrawlTargetEdge.HasValue ? baseBuilder.CrawlLog.LastLinkItem : null);"), "Fable N1: a committed goal's lane decisions are logged while the link is unpublished");
			Assert.That(body, Does.Not.Contain("BotRng").And.Not.Contain("QueueOrder").And.Not.Contain("Order.").And.Not.Contain("TryClaim").And.Not.Contain("Feasible"));

			var log = Source("mods/CA/Traits/BotModules/BotModuleLogic/CrawlDecisionLog.cs");
			var logStart = log.IndexOf("public void LinkWait(", StringComparison.Ordinal);
			var logBody = log.Substring(logStart, log.IndexOf("/// <summary>A READY crawl link is held", logStart, StringComparison.Ordinal) - logStart);
			Assert.That(logBody, Does.Contain("if (!Active)\n\t\t\t\treturn;"));
			Assert.That(logBody, Does.Not.Contain("BotRng").And.Not.Contain("Order."));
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
