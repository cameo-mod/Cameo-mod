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
using OpenRA.Mods.Cameo.Dev;
using Outcome = OpenRA.Mods.CA.Traits.BaseBuilderQueueEvalCA.CrawlOutcome;
using Verdict = OpenRA.Mods.CA.Traits.CrawlProbeCA.Verdict;
using Choice = OpenRA.Mods.CA.Traits.CrawlProbeCA.Choice;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-FIX-E C4 / X6 crawl_exhausted_keep_cash (ablation crawl_link_probe; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_01 X6, _02 C4, _03 C4 N5/N6, Leader GO with K1). The pre-start probe runs the
	// placement's forward search at the claim; a proven exhaustion refuses the crawl want and the QUEUE-BUSY rescue takes the lane; K1: with nothing else feasible the link starts as on master when
	// it is affordable with a legal base cell. Pure helpers (CrawlProbeCA) for the decisions, source pins for the wiring. Tests (a)-(g) of _03, with (c) split by K1 into (c1) and (c2).
	[TestFixture]
	public sealed class CrawlExhaustedKeepCashTest
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";
		const int Bound = 3000;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Probe() => Source(Dir + "BaseBuilderQueueManagerCA.CrawlProbe.cs");

		static string Pipeline() => Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01.cs");

		static string Manager() => Source(Dir + "BaseBuilderQueueManagerCA.cs");

		static string Section(string src, string from, string to)
		{
			var start = src.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = src.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return src.Substring(start, end - start);
		}

		[Test]
		public void TheSearchOutcomeMapsToTheProbeVerdict()
		{
			Assert.That(CrawlProbeCA.VerdictOf(true, Outcome.Found), Is.EqualTo(Verdict.Found));
			Assert.That(CrawlProbeCA.VerdictOf(false, Outcome.ProvenExhausted), Is.EqualTo(Verdict.Exhausted), "only the proven verdict refuses");
			Assert.That(CrawlProbeCA.VerdictOf(false, Outcome.YieldBudget), Is.EqualTo(Verdict.Pending));
			Assert.That(CrawlProbeCA.VerdictOf(false, Outcome.TemporarilyBlocked), Is.EqualTo(Verdict.Pending));
			Assert.That(CrawlProbeCA.VerdictOf(false, Outcome.RevalidationRequired), Is.EqualTo(Verdict.Pending));
		}

		// (a) exhausted, other planner candidates: the link's claim is refused, the planner admits its next candidate in the same call, and the target parks.
		[Test]
		public void A_ExhaustedWithOtherCandidatesStartsAnotherItemAndParks()
		{
			Assert.That(CrawlProbeCA.Refuses(true, true, true, Verdict.Exhausted), Is.True);
			Assert.That(CrawlProbeCA.Settle("powr", "barr"), Is.EqualTo(Choice.KeepCash));
			Assert.That(CrawlProbeCA.ParksTarget("powr", "barr"), Is.True);

			// the refusal is inside A7, before the crawl claim, so a refused claim holds nothing; the planner's candidate stage is handed in
			var claim = Section(Pipeline(), "bool PipelineTryClaim(", "// RATIO-2X-01");
			Assert.That(claim, Does.Contain("bool PipelineTryClaim(ProductionQueue queue, IBotExpansionTargetProvider law, string admitted, BaseBuildStage? stage = null)"));
			Assert.That(claim.IndexOf("CrawlProbeRefuses(queue, law, admitted, stage)", StringComparison.Ordinal),
				Is.LessThan(claim.IndexOf("law.TryClaimCrawlLink(queue.Actor, admitted", StringComparison.Ordinal)), "the probe answers before the claim is taken");
			Assert.That(Pipeline(), Does.Contain("public bool TryClaim(BaseBuildCandidate candidate, string admitted) => qm.PipelineTryClaim(queue, law, admitted, candidate.Stage);"));

			// the settle runs after the pick is known and before the start's side effects; the park is the existing CrawlLinkNoAdvance
			var planned = Pipeline();
			// POWER-OVERBUILD-01: the common power veto sits between the item lookup and the settle, so a vetoed plant never settles the probe (it did not take the lane).
			var itemAt = planned.IndexOf("var item = world.Map.Rules.Actors[pickName];", StringComparison.Ordinal);
			var vetoAt = planned.IndexOf("if (!powerAdmitted || RefFirstServiceBlocks(item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))\n\t\t\t\treturn false;", StringComparison.Ordinal);
			var settleAt = planned.IndexOf("CrawlProbeSettle(law, item.Name);", StringComparison.Ordinal);
			Assert.That(itemAt, Is.GreaterThanOrEqualTo(0));
			Assert.That(vetoAt, Is.GreaterThan(itemAt), "the power veto follows the item lookup");
			Assert.That(settleAt, Is.GreaterThan(vetoAt), "the settle runs after the veto, only for an item that will start");
			Assert.That(settleAt, Is.LessThan(planned.IndexOf("if (!AdmitPlanned(bot, queue, item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))", StringComparison.Ordinal)));
			Assert.That(planned.IndexOf("crawlProbeRefused = null;", StringComparison.Ordinal), Is.LessThan(planned.IndexOf("var pick = BaseBuildPlanCA.Plan(", StringComparison.Ordinal)), "a refusal belongs to one sweep");
			Assert.That(Probe(), Does.Contain("if (CrawlProbeCA.ParksTarget(refused, started) && law != null && law.WantedLinkBuilding == refused)\n\t\t\t\tlaw.CrawlLinkNoAdvance();"));
		}

		// (b) exhausted, the link is the only planner want, rescue on: the rescue admits through the same PipelineTryClaim (no stage = the probe applies), so it skips the link and its pick starts.
		[Test]
		public void B_ExhaustedOnlyWantTheRescuePickStarts()
		{
			var rescue = Source(Dir + "BaseBuilderQueueManagerCA.QueueBusy01.cs");
			Assert.That(rescue, Does.Contain("if (!PipelineFeasible(queue, names, power, snapshot, new BaseBuildCandidate(n, s), out var a) || !PipelineTryClaim(queue, law, a))"), "the rescue's claim is the stage-less one");
			Assert.That(Probe(), Does.Contain("(stage.HasValue && stage.Value != BaseBuildStage.S2ExpansionRefinery)"), "no stage (the rescue) or the crawl want's stage");
			Assert.That(CrawlProbeCA.Settle("powr", "dome"), Is.EqualTo(Choice.KeepCash));
			Assert.That(CrawlProbeCA.ParksTarget("powr", "dome"), Is.True);
		}

		// (c1) K1: exhausted, the rescue finds nothing, the link is affordable with a legal base cell: it starts as on master (start_no_alternative), with no park.
		[Test]
		public void C1_NothingElseFeasibleTheAffordableLinkWithABaseCellStarts()
		{
			Assert.That(CrawlProbeCA.NoAlternativeAdmits(() => true, () => true, () => true), Is.True);
			Assert.That(CrawlProbeCA.Settle("powr", "powr"), Is.EqualTo(Choice.StartNoAlternative));
			Assert.That(CrawlProbeCA.ChoiceName(Choice.StartNoAlternative), Is.EqualTo("start_no_alternative"));
			Assert.That(CrawlProbeCA.ParksTarget("powr", "powr"), Is.False, "the K1 link is placed as on master (its own placement parks if still exhausted)");

			var planned = Pipeline();
			var rescue = planned.IndexOf("var rescue = QueueBusyRescue(queue, buildable, power, snapshot, law);", StringComparison.Ordinal);
			var k1 = planned.IndexOf("rescue ??= CrawlProbeNoAlternative(queue, buildable, power, snapshot, law);", StringComparison.Ordinal);
			var empty = planned.IndexOf("if (rescue == null)", StringComparison.Ordinal);
			Assert.That(rescue, Is.GreaterThan(0));
			Assert.That(k1, Is.GreaterThan(rescue), "K1 only after the rescue, the single owner of the lane");
			Assert.That(empty, Is.GreaterThan(k1));

			// master's admission: the planner's feasibility at the crawl want's stage, the legal base cell, the crawl claim; in that order
			var k1Body = Section(Probe(), "CrawlProbeNoAlternative(ProductionQueue queue", "// K1's legal base cell");
			Assert.That(k1Body, Does.Contain("PipelineFeasible(queue, names, power, snapshot, new BaseBuildCandidate(link, BaseBuildStage.S2ExpansionRefinery), out var admitted) && admitted == link"));
			Assert.That(k1Body, Does.Contain("law.TryClaimCrawlLink(queue.Actor, link, baseBuilder.ProductionCost(queue, info))"));
			Assert.That(k1Body.IndexOf("PipelineFeasible(", StringComparison.Ordinal), Is.LessThan(k1Body.IndexOf("CrawlProbeBaseCell(", StringComparison.Ordinal)));
			Assert.That(k1Body.IndexOf("CrawlProbeBaseCell(", StringComparison.Ordinal), Is.LessThan(k1Body.IndexOf("TryClaimCrawlLink(", StringComparison.Ordinal)));
			Assert.That(k1Body, Does.Contain("if (link == null || law == null || law.WantedLinkBuilding != link"), "no refusal on this sweep = null at once");
		}

		// (c2) K1 fails (no cash, no legal base cell, a limit): the lane idles, the want stays, and queue_empty names one of the USER's three reasons.
		[Test]
		public void C2_NothingFeasibleAndNoAdmissibleLinkTheLaneIdlesForAUserReason()
		{
			var calls = 0;
			Assert.That(CrawlProbeCA.NoAlternativeAdmits(() => false, () => { calls++; return true; }, () => { calls++; return true; }), Is.False);
			Assert.That(calls, Is.EqualTo(0), "an unaffordable link never walks the base annulus nor takes the claim");
			Assert.That(CrawlProbeCA.NoAlternativeAdmits(() => true, () => false, () => { calls++; return true; }), Is.False);
			Assert.That(calls, Is.EqualTo(0), "no base cell = no claim");

			Assert.That(CrawlProbeCA.Settle("powr", null), Is.EqualTo(Choice.KeepCash));
			Assert.That(CrawlProbeCA.ParksTarget("powr", null), Is.False, "an idle lane keeps the want, as master keeps an unaffordable one");

			Assert.That(Pipeline(), Does.Contain("CrawlProbeSettle(law, null); // X6: the lane idles for a USER reason, the want stays (no park)\n\t\t\t\t\tQueueBusyLogEmpty(queue, buildable, snapshot);"));
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.QueueBusy01.cs"), Does.Contain("|| info.Name == crawlProbeNoBaseCell)"), "a refused link with no legal base cell counts as no_legal_space");
			Assert.That(Probe(), Does.Contain("crawlProbeNoBaseCell = link;"));

			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 1, 1, 0, 0, 0, null)).Reason, Is.EqualTo(QueueBusyCA.CashStarved));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 1, 0, 0, 0, null)).Reason, Is.EqualTo(QueueBusyCA.NoLegalSpace));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 1, 0, 0, null)).Reason, Is.EqualTo(QueueBusyCA.LimitReached));
		}

		// (d) the row off, its ablation, or this queue's QUEUE-BUSY rescue off: master (the claim never consults the probe; placement as before).
		[Test]
		public void D_RowOffOrRescueOffIsMaster()
		{
			Assert.That(CrawlProbeCA.Refuses(false, true, true, Verdict.Exhausted), Is.False);
			Assert.That(Probe(), Does.Contain("bool CrawlKeepCashOn(IBotExpansionTargetProvider law) => law != null && law.CrawlExhaustedKeepCash && QueueBusyOn;"));
			Assert.That(Source("mods/CA/Traits/BotModules/IBotExpansionTargetProvider.cs"), Does.Contain("bool CrawlExhaustedKeepCash => false;"), "every other provider: off");

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlKeepCash.cs");
			Assert.That(planner, Does.Contain("bool CrawlExhaustedKeepCashOn => Info.CrawlExhaustedKeepCash && CrawlAdvanceSearchOn && !ablateCrawlLinkProbe.Off(player, AblationIds.CrawlLinkProbe);"));
			Assert.That(planner, Does.Contain("bool IBotExpansionTargetProvider.CrawlExhaustedKeepCash => CrawlExhaustedKeepCashOn;"));

			// the refusal, the placement reuse and the after_probe field all start from the same test
			var refuses = Section(Probe(), "bool CrawlProbeRefuses(", "// The probe:");
			Assert.That(refuses, Does.Contain("if (!CrawlKeepCashOn(law) ||"));
			var placement = Section(Probe(), "CrawlProbePlacement(string actorType", "// The placed actor of a stored variant");
			Assert.That(placement, Does.Contain("afterProbe = null;\n\t\t\tif (!CrawlKeepCashOn(law))\n\t\t\t\treturn null;"), "row off: no reuse and no after_probe field");

			// review f0ac74cf (note): the closures live in helpers called only past the row and record checks, so an idle sweep or a placement with the row off allocates none
			Assert.That(Section(Probe(), "CrawlProbeNoAlternative(ProductionQueue queue", "bool CrawlProbeNoAlternativeAdmits("), Does.Not.Contain("() =>"));
			Assert.That(Section(Probe(), "CrawlProbePlacement(string actorType", "bool CrawlProbeStillPlaceable("), Does.Not.Contain("() =>"));
		}

		// (e) pending (a yield): never a refusal, the link starts.
		[Test]
		public void E_PendingStartsTheLink()
		{
			Assert.That(CrawlProbeCA.Refuses(true, true, true, Verdict.Pending), Is.False);
			Assert.That(CrawlProbeCA.Refuses(true, true, true, Verdict.Found), Is.False);
			Assert.That(CrawlProbeCA.Reusable(Verdict.Pending, false, 10, Bound, false), Is.False, "the next claim resumes the search at its cursor");
			Assert.That(CrawlProbeCA.Reusable(Verdict.Pending, false, 0, Bound, true), Is.True, "one probe per tick and key");
			Assert.That(Probe(), Does.Contain("if (target == null || !law.CrawlAdvanceOnly || !law.CrawlAdvanceSearch)\n\t\t\t\treturn CrawlProbeCA.Verdict.Pending;"));
		}

		// (f) found and still forward at Done: placed at the found cell, with no new search.
		[Test]
		public void F_FoundAndStillForwardIsPlacedAtTheFoundCell()
		{
			Assert.That(CrawlProbeCA.StillPlaceable(() => true, () => true, () => true), Is.True);
			Assert.That(CrawlProbeCA.Reusable(Verdict.Found, false, 1200, Bound, false), Is.True);
			Assert.That(CrawlProbeCA.Reusable(Verdict.Found, true, 1200, Bound, false), Is.False, "a used cell is not offered twice");
			Assert.That(CrawlProbeCA.Reusable(Verdict.Found, false, Bound + 1, Bound, false), Is.False, "older than the park knob");

			var manager = Manager();
			var reuse = manager.IndexOf("CrawlProbePlacement(actorType, producer, crawlAim.Value, anchor, frontierTiles, crawlLaw, out afterProbe) is { } probed", StringComparison.Ordinal);
			Assert.That(reuse, Is.GreaterThan(0));
			Assert.That(reuse, Is.LessThan(manager.IndexOf("var searchStats = advanceSearch\n", StringComparison.Ordinal)), "before the search");
			Assert.That(manager.IndexOf("var advanceSearch = advanceOnly && frontierTiles.Count > 0 && crawlLaw.CrawlAdvanceSearch;", StringComparison.Ordinal), Is.LessThan(reuse), "only on the advance-search path");
			Assert.That(manager, Does.Contain("baseBuilder.CrawlLog.Picked(actorType, probed.Location.Value, crawlAim.Value, CrawlProbeFoundStats(probed.Variant), world.WorldTick);\n"));

			var placement = Section(Probe(), "CrawlProbePlacement(string actorType", "// The placed actor of a stored variant");
			Assert.That(placement, Does.Contain("() => world.CanPlaceBuilding(cell, info, bi, null),"));
			Assert.That(placement, Does.Contain("() => bi.IsCloseEnoughToBase(world, player, info, producer, cell),"));
			Assert.That(placement, Does.Contain("() => BaseBuilderQueueEvalCA.AdvancesFrontier(bi.Tiles(cell), frontierTiles, aim));"));
			Assert.That(placement.IndexOf("crawlProbe.Used = true;", StringComparison.Ordinal), Is.LessThan(placement.IndexOf("CrawlProbeCA.StillPlaceable(", StringComparison.Ordinal)), "one try per found cell");
		}

		// (g) found, but the frontier moved during the build (no longer forward) or the cell was taken: the normal search runs.
		[Test]
		public void G_FoundButTheFrontierMovedRunsTheNormalSearch()
		{
			Assert.That(CrawlProbeCA.StillPlaceable(() => true, () => true, () => false), Is.False);
			var tested = false;
			Assert.That(CrawlProbeCA.StillPlaceable(() => false, () => true, () => { tested = true; return true; }), Is.False);
			Assert.That(tested, Is.False, "a taken cell is not tested for advance");

			// a null reuse falls through to the unchanged search block, which keeps every pin of crawl_advance_search
			var manager = Manager();
			Assert.That(manager, Does.Contain("\t\t\t\t\t\t\treturn probed;\n\t\t\t\t\t\t}\n\n\t\t\t\t\t\tvar searchStats = advanceSearch\n"));
		}

		[Test]
		public void TheProbeIsThePlacementsOwnBudgetedSearch()
		{
			var probe = Section(Probe(), "CrawlProbeCA.Verdict CrawlProbe(Actor producer", "// K1 (Leader GO)");
			Assert.That(probe, Does.Contain("var aim = law.CrawlTargetEdge ?? target.Value;"), "the placement's aim");
			Assert.That(probe, Does.Contain("var frontierTiles = OwnBuildableAreaTiles(law.CrawlAllyAnchor);"));
			Assert.That(probe, Does.Contain("findPos(item, true, producer, anchor, aim, 0, baseBuilder.Info.BaseCrawlRadius, bypassAdvisor: true,\n\t\t\t\tadvanceFrontier: frontierTiles, advanceStats: stats);"));
			Assert.That(probe, Does.Contain("CrawlProbeCA.Reusable(crawlProbe.Verdict, crawlProbe.Used, crawlProbe.Age(now), law.CrawlSearchBoundTicks, crawlProbe.Tick == now)"), "records live for the park knob, one search per tick");
			Assert.That(probe, Does.Not.Contain("BotRng"), "no draw of its own (findPos's variant draw is the placement's)");

			// N5: the S1 power stage and another stage's A5 swap keep master's claim; the MCV prerequisite of the same type is not the crawl want
			Assert.That(CrawlProbeCA.Refuses(true, true, false, Verdict.Exhausted), Is.False);
			Assert.That(CrawlProbeCA.Refuses(true, false, true, Verdict.Exhausted), Is.False);
			Assert.That(Probe(), Does.Contain("|| admitted == law.WantedMcvPrerequisite)"));
		}

		[Test]
		public void AnExhaustedRecordStandsForTheParkKnobWhileTheAimHolds()
		{
			Assert.That(CrawlProbeCA.Reusable(Verdict.Exhausted, false, Bound, Bound, false), Is.True);
			Assert.That(CrawlProbeCA.Reusable(Verdict.Exhausted, false, Bound + 1, Bound, false), Is.False);
			Assert.That(CrawlProbeCA.Reusable(Verdict.Exhausted, false, -1, Bound, false), Is.False, "no record");

			var record = new CrawlProbeCA.Record();
			Assert.That(record.Matches("powr", new CPos(5, 5)), Is.False);
			Assert.That(record.Age(100), Is.EqualTo(-1));
			record.Set("powr", new CPos(5, 5), new CPos(1, 1), Verdict.Exhausted, null, 0, 128, 100);
			record.BaseCellTick = 100;
			record.BaseCellOk = true;
			Assert.That(record.Matches("powr", new CPos(5, 5)), Is.True);
			Assert.That(record.Matches("powr", new CPos(6, 5)), Is.False, "a changed aim drops the record");
			Assert.That(record.Age(400), Is.EqualTo(300));

			record.Set("powr", new CPos(5, 5), new CPos(1, 1), Verdict.Found, new CPos(3, 3), 2, 40, 500);
			Assert.That(record.BaseCellTick, Is.EqualTo(100), "the same key keeps K1's base-cell answer");
			Assert.That(record.Used, Is.False);
			record.Set("apwr", new CPos(5, 5), new CPos(1, 1), Verdict.Found, new CPos(3, 3), 0, 40, 600);
			Assert.That(record.BaseCellTick, Is.EqualTo(-1), "a new key re-tests the base cell");

			Assert.That(CrawlProbeCA.BaseCellCached(100, 100 + CrawlProbeCA.BaseCellRecheckTicks - 1), Is.True);
			Assert.That(CrawlProbeCA.BaseCellCached(100, 100 + CrawlProbeCA.BaseCellRecheckTicks), Is.False);
			Assert.That(CrawlProbeCA.BaseCellCached(-1, 100), Is.False);
		}

		[Test]
		public void TheRowsCarryTheDesignFields()
		{
			var line = CrawlDecisionLog.LinkProbeLine(3, 700, "powr", new CPos(60, 61), "exhausted", 128, "keep_cash", "dome", 40).Build();
			Assert.That(line, Does.Contain("\"decision\":\"crawl_link_probe\""));
			Assert.That(line, Does.Contain("\"item\":\"powr\""));
			Assert.That(line, Does.Contain("\"aim_x\":60,\"aim_y\":61"));
			Assert.That(line, Does.Contain("\"verdict\":\"exhausted\",\"scanned\":128,\"choice\":\"keep_cash\",\"rescue_pick\":\"dome\",\"probe_age\":40"));
			Assert.That(CrawlDecisionLog.LinkProbeLine(3, 700, "powr", new CPos(1, 1), "found", 9, "start", null, 0).Build(), Does.Contain("\"rescue_pick\":\"\""));

			Assert.That(CrawlDecisionLog.LinkProbeDue(null, int.MinValue / 2, "a", 0), Is.True);
			Assert.That(CrawlDecisionLog.LinkProbeDue("a", 0, "a", CrawlDecisionLog.LinkWaitRepeatTicks - 1), Is.False);
			Assert.That(CrawlDecisionLog.LinkProbeDue("a", 0, "a", CrawlDecisionLog.LinkWaitRepeatTicks), Is.True);
			Assert.That(CrawlDecisionLog.LinkProbeDue("a", 0, "b", 1), Is.True);

			var stats = new BaseBuilderQueueEvalCA.CrawlSearchStats();
			var off = CrawlDecisionLog.NoForwardLine(4, 900, "powr", new CPos(60, 61), new CPos(40, 41), null, stats).Build();
			Assert.That(off, Does.Not.Contain("after_probe"), "row off: no field");
			var after = CrawlDecisionLog.NoForwardLine(4, 900, "powr", new CPos(60, 61), new CPos(40, 41), null, stats, null, -1, true).Build();
			Assert.That(after, Does.Contain("\"after_probe\":true"));
			Assert.That(CrawlDecisionLog.NoForwardLine(4, 900, "powr", new CPos(60, 61), new CPos(40, 41), null, stats, null, -1, false).Build(), Does.Contain("\"after_probe\":false"));

			Assert.That(CrawlProbeCA.VerdictName(Verdict.Found), Is.EqualTo("found"));
			Assert.That(CrawlProbeCA.VerdictName(Verdict.Pending), Is.EqualTo("pending"));
			Assert.That(CrawlProbeCA.VerdictName(Verdict.Exhausted), Is.EqualTo("exhausted"));
			Assert.That(CrawlProbeCA.ChoiceName(Choice.Start), Is.EqualTo("start"));
			Assert.That(CrawlProbeCA.ChoiceName(Choice.KeepCash), Is.EqualTo("keep_cash"));
			Assert.That(CrawlProbeCA.Settle(null, "dome"), Is.EqualTo(Choice.None), "no refusal, nothing to settle");
		}

		[Test]
		public void TheProbeRowIsDevOnly()
		{
			var probe = Probe();
			Assert.That(probe, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CrawlProbeObserved(string item, CrawlProbeCA.Choice choice, string started)\n\t\t{\n#if CAMEO_DEV_LOGGING\n\t\t\tif (!baseBuilder.CrawlLog.Active"));
			Assert.That(Pipeline(), Does.Contain("CrawlProbeObserved(admitted, CrawlProbeCA.Choice.Start, admitted); // DEV only"));
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndRegistered()
		{
			Assert.That(AblationIds.CrawlLinkProbe, Is.EqualTo("crawl_link_probe"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_link_probe"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), Does.Contain("public readonly bool CrawlExhaustedKeepCash = false;"), "off in code");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tCrawlExhaustedKeepCash: true\n"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_link_probe: restraint"));
			Assert.That(switches, Does.Contain("\n  crawl_link_probe: [crawl_advance_search]"), "review R3: the dependency is in the table");
			Assert.That(switches, Does.Contain("\n  crawl_advance_search: capability"), "a needs entry must name a group");
			Assert.That(switches, Does.Contain("\n  crawl_advance_search:              # CR-013"));
			Assert.That(switches, Does.Contain("\n  crawl_link_probe:                  # CRAWL-FIX-E X6"));
			Assert.That(switches, Does.Contain("      CrawlExhaustedKeepCash: true"));
		}
	}
}
