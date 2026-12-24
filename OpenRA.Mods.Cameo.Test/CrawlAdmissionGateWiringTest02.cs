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
using OpenRA.Mods.Cameo.Traits.BotModules;
using Inputs = OpenRA.Mods.Cameo.Traits.BotModules.CrawlAdmissionRule.Inputs;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S3 part b: the safety gate is wired to two inputs of design D5 behind the rows crawl_cover_aim and crawl_admission_corridor. The pure rules
	// are pinned in CrawlAdmissionRuleTest; this file pins the wiring (source text), the rows and the learned knob.
	[TestFixture]
	public sealed class CrawlAdmissionGateWiringTest02
	{
		// GATE-FIX e738fb65 successor: source shape changed in reviewed commit 8c4b55374; pinned original remains unedited.
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Gate() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlAdmissionGate.cs");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "section start: " + from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "section end: " + to);
			return text.Substring(start, end - start);
		}

		static string Safety() => Section(Planner(), "bool UpdateCrawlSafety(", "int FrontCoverValue(CPos frontier");

		[Test]
		public void TheRowsAreOffInCodeArmedInTheGenericYamlAndRegistered()
		{
			Assert.That(AblationIds.CrawlCoverAim, Is.EqualTo("crawl_cover_aim"));
			Assert.That(AblationIds.CrawlAdmissionCorridor, Is.EqualTo("crawl_admission_corridor"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_cover_aim"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_admission_corridor"));

			Assert.That(Planner(), Does.Contain("public readonly bool CrawlCoverAim = false;"), "off in code");
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlAdmissionCorridor = false;"), "off in code");
			Assert.That(Gate(), Does.Contain("bool CrawlCoverAimOn => Info.CrawlCoverAim && Info.UseCrawlSafety && !ablateCrawlCoverAim.Off(player, AblationIds.CrawlCoverAim);"));
			Assert.That(Gate(), Does.Contain(
				"bool CrawlAdmissionCorridorOn => Info.CrawlAdmissionCorridor && Info.UseCrawlSafety && !ablateCrawlAdmissionCorridor.Off(player, AblationIds.CrawlAdmissionCorridor);"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("\t\tCrawlCoverAim: true\n"));
			Assert.That(yaml, Does.Contain("\t\tCrawlAdmissionCorridor: true\n"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_cover_aim: [BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_admission_corridor: [BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_cover_aim: restraint"));
			Assert.That(switches, Does.Contain("\n  crawl_admission_corridor: restraint"));
			Assert.That(switches, Does.Contain("      CrawlCoverAim: true"));
			Assert.That(switches, Does.Contain("      CrawlAdmissionCorridor: true"));
		}

		[Test]
		public void OneLinkPerAdmission()
		{
			// The row: off in code, armed in the generic yaml, registered.
			Assert.That(AblationIds.CrawlAdmissionEachLink, Is.EqualTo("crawl_admission_each_link"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("crawl_admission_each_link"));
			Assert.That(Planner(), Does.Contain("public readonly bool CrawlAdmissionEachLink = false;"));
			Assert.That(Gate(), Does.Contain(
				"bool CrawlAdmissionEachLinkOn => Info.CrawlAdmissionEachLink && Info.UseCrawlSafety && !ablateCrawlAdmissionEachLink.Off(player, AblationIds.CrawlAdmissionEachLink);"));
			Assert.That(Source("packaging/ai.yaml").Replace("\r\n", "\n"), Does.Contain("\t\tCrawlAdmissionEachLink: true\n"));
			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  crawl_admission_each_link: [BY_crawl_safety]"));
			Assert.That(switches, Does.Contain("\n  crawl_admission_each_link: restraint"));
			Assert.That(switches, Does.Contain("      CrawlAdmissionEachLink: true"));

			// The wiring: both published wants open an admission; the claim tests it before the allowance; the queue reports the order at both StartProduction sites.
			var planner = Planner();
			Assert.That(planner, Does.Contain("wantWasMandatory = crawlWantBypassedRefineryGate && mandatoryPower;\n\t\t\t\t\tOpenCrawlAdmission();"));
			Assert.That(planner, Does.Contain("wantWasMandatory = mandatoryPower;\n\t\t\tOpenCrawlAdmission();"));
			var spent = planner.IndexOf("if (currentCrawlIntent && CrawlAdmissionSpent(mandatoryAdmission))\n\t\t\t\treturn RefusedBySpentAdmission();", StringComparison.Ordinal);
			var allowance = planner.IndexOf("var allowanceAccepts = crawlAllowance.TryClaim(owner, item, cost, mandatoryAdmission,", StringComparison.Ordinal);
			Assert.That(spent, Is.GreaterThanOrEqualTo(0));
			Assert.That(allowance, Is.GreaterThan(spent), "a used admission claims nothing on the allowance");
			Assert.That(Gate(), Does.Contain("CrawlAdmissionEachLinkOn && !mandatory && !CrawlAdmissionRule.AdmissionOpen(crawlAdmissionId, crawlPaidAdmission);"), "mandatory power is never refused");
			Assert.That(Gate(), Does.Contain("if (!LawActive || !Info.DriveBaseCrawl || item != wantedLinkBuilding)\n\t\t\t\treturn;\n"));
			Assert.That(Gate(), Does.Contain("crawlClaimItem = null;\n\t\t\tcrawlPaidAdmission = crawlAdmissionId;"), "only after the claim tag matched");
			const string Report = "baseBuilder.RefineryLawProvider()?.NoteCrawlLinkOrdered(queue.Actor, item.Name);";
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs"), Does.Contain(Report));
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs"), Does.Contain(Report));
			Assert.That(Source("mods/CA/Traits/BotModules/IBotExpansionTargetProvider.cs"), Does.Contain("void NoteCrawlLinkOrdered(object owner, string item) { }"), "default: nothing");

			// The rule: nothing admitted yet = closed; a new admission is open until a link used it; the next plan opens the next one (the exit).
			Assert.That(CrawlAdmissionRule.AdmissionOpen(-1, -1), Is.False);
			var first = CrawlAdmissionRule.NextAdmission(-1);
			Assert.That(first, Is.EqualTo(0));
			Assert.That(CrawlAdmissionRule.AdmissionOpen(first, -1), Is.True);
			Assert.That(CrawlAdmissionRule.AdmissionOpen(first, first), Is.False, "the ordered link used it");
			var second = CrawlAdmissionRule.NextAdmission(first);
			Assert.That(CrawlAdmissionRule.AdmissionOpen(second, first), Is.True, "the next plan's admission");
			Assert.That(CrawlAdmissionRule.NextAdmission(int.MaxValue), Is.EqualTo(0), "never negative");
		}

		[Test]
		public void TheOrderedLinkLeavingProductionPlansAtOnceAndOnlyOnce()
		{
			// Orchestrator ruling on S3-f: no slowdown. The rule fires once, when a link that was seen in production is gone from the queue.
			var state = CrawlAdmissionRule.StepOrder(CrawlAdmissionRule.OrderNone, false, 0, 250, out var fire);
			Assert.That((state, fire), Is.EqualTo((CrawlAdmissionRule.OrderNone, false)), "nothing ordered: nothing watched");
			state = CrawlAdmissionRule.StepOrder(CrawlAdmissionRule.OrderIssued, false, 3, 250, out fire);
			Assert.That((state, fire), Is.EqualTo((CrawlAdmissionRule.OrderIssued, false)), "the order is not in the queue yet");
			state = CrawlAdmissionRule.StepOrder(state, true, 4, 250, out fire);
			Assert.That((state, fire), Is.EqualTo((CrawlAdmissionRule.OrderInProduction, false)));
			state = CrawlAdmissionRule.StepOrder(state, true, 900, 250, out fire);
			Assert.That((state, fire), Is.EqualTo((CrawlAdmissionRule.OrderInProduction, false)), "a slow build is still watched");
			state = CrawlAdmissionRule.StepOrder(state, false, 901, 250, out fire);
			Assert.That((state, fire), Is.EqualTo((CrawlAdmissionRule.OrderNone, true)), "left production: plan now");
			state = CrawlAdmissionRule.StepOrder(state, false, 902, 250, out fire);
			Assert.That((state, fire), Is.EqualTo((CrawlAdmissionRule.OrderNone, false)), "at most once per ordered link");
			state = CrawlAdmissionRule.StepOrder(CrawlAdmissionRule.OrderIssued, false, 251, 250, out fire);
			Assert.That((state, fire), Is.EqualTo((CrawlAdmissionRule.OrderNone, false)), "an order that never arrived ends the watch without a plan");

			// The wiring: the watch is stepped once per BotTick call before the cadence test, and the cadence call stays unconditional.
			Assert.That(Planner(), Does.Contain(
				"var crawlEarlyReplan = CrawlEarlyReplanDue();\n\t\t\tvar regularReplan = ReplanDue(bot);\n\t\t\tif (!CrawlEarlyReplanSlot(bot, crawlEarlyReplan, regularReplan) && !regularReplan)\n\t\t\t\treturn;\n\n\t\t\tReplan(bot);"));
			var due = Section(Gate(), "bool CrawlEarlyReplanDue()", "int crawlEarlyDueTick = -1;");
			Assert.That(due, Does.Contain("if (crawlOrderState == CrawlAdmissionRule.OrderNone)\n\t\t\t\treturn false;"), "no order: no queue read");
			Assert.That(due, Does.Contain("if (crawlOrderQueues == null || !CrawlAdmissionEachLinkOn)"), "row off: the watch ends");
			Assert.That(due, Does.Contain("CrawlAdmissionRule.StepOrder(crawlOrderState, inProduction, world.WorldTick - crawlOrderTick, Info.ReplanTicks, out var fire);"));
			Assert.That(due, Does.Not.Contain("world.Actors").And.Not.Contain("FindActorsInCircle"), "one producer's queues only");
		}

		// Review note N3 (R_CRAWL_S3G_ED54FAEF_ORCH_01): the early plan runs on the bot's next stagger slot, so the early plans of two bots never share a tick.
		[Test]
		public void TheEarlyPlanWaitsForTheBotsStaggerSlot()
		{
			var period = CrawlAdmissionRule.EarlySlotTicks;
			Assert.That(period, Is.EqualTo(25));

			// No stagger phase (one bot): the firing tick.
			var due = CrawlAdmissionRule.StepEarlySlot(-1, true, false, 1003, false, 0, period, out var plan);
			Assert.That((due, plan), Is.EqualTo((-1, true)));

			// Phase 7: fired at 1003 (1003 % 25 = 3), so the slot is tick 1007; nothing before it, one plan on it, nothing after.
			due = CrawlAdmissionRule.StepEarlySlot(-1, true, false, 1003, true, 7, period, out plan);
			Assert.That((due, plan), Is.EqualTo((1007, false)));
			due = CrawlAdmissionRule.StepEarlySlot(due, false, false, 1006, true, 0, period, out plan);
			Assert.That((due, plan), Is.EqualTo((1007, false)));
			due = CrawlAdmissionRule.StepEarlySlot(due, false, false, 1007, false, 0, period, out plan);
			Assert.That((due, plan), Is.EqualTo((-1, true)));
			due = CrawlAdmissionRule.StepEarlySlot(due, false, false, 1008, false, 0, period, out plan);
			Assert.That((due, plan), Is.EqualTo((-1, false)), "at most one early plan per fire");

			// A slot already passed in this period: the next period's slot. A fire on the slot itself plans on it.
			due = CrawlAdmissionRule.StepEarlySlot(-1, true, false, 1010, true, 7, period, out plan);
			Assert.That((due, plan), Is.EqualTo((1032, false)));
			due = CrawlAdmissionRule.StepEarlySlot(-1, true, false, 1032, true, 7, period, out plan);
			Assert.That((due, plan), Is.EqualTo((-1, true)));

			// A visit that skipped the slot tick still plans (the first call at or after it).
			due = CrawlAdmissionRule.StepEarlySlot(1007, false, false, 1011, false, 0, period, out plan);
			Assert.That((due, plan), Is.EqualTo((-1, true)));

			// A regular plan uses the pending early plan up, and a fire on a regular plan's call is used up too.
			due = CrawlAdmissionRule.StepEarlySlot(1007, false, true, 1005, false, 0, period, out plan);
			Assert.That((due, plan), Is.EqualTo((-1, false)));
			due = CrawlAdmissionRule.StepEarlySlot(-1, true, true, 1005, true, 7, period, out plan);
			Assert.That((due, plan), Is.EqualTo((-1, false)));

			// Two bots of one family, phases 0 and 2, fired on the same tick: different slot ticks.
			var a = CrawlAdmissionRule.StepEarlySlot(-1, true, false, 1001, true, 0, period, out _);
			var b = CrawlAdmissionRule.StepEarlySlot(-1, true, false, 1001, true, 2, period, out _);
			Assert.That((a, b), Is.EqualTo((1025, 1002)));

			var slot = Section(Gate(), "bool CrawlEarlyReplanSlot(IBot bot, bool fired, bool regularPlan)", "int crawlGateKnobsTick");
			Assert.That(slot, Does.Contain("var phased = fired && BotSlotPhases.TryResolve(bot, CrawlAdmissionRule.EarlySlotTicks, out phase);"), "the phase is read only on a fire");
			Assert.That(slot, Does.Contain("CrawlAdmissionRule.StepEarlySlot(crawlEarlyDueTick, fired, regularPlan, world.WorldTick, phased, phase, CrawlAdmissionRule.EarlySlotTicks, out var plan);"));
		}

		// Review notes N2 and N4.
		[Test]
		public void OnlyAnOrderFromTheCrawlClaimUsesTheAdmissionAndTheWatchDropsItsQueues()
		{
			Assert.That(CrawlAdmissionRule.OrderFromClaim(true, true), Is.True);
			Assert.That(CrawlAdmissionRule.OrderFromClaim(false, true), Is.False, "another producer's order of the same building");
			Assert.That(CrawlAdmissionRule.OrderFromClaim(true, false), Is.False);

			Assert.That(Gate(), Does.Contain("if (!CrawlAdmissionRule.OrderFromClaim(ReferenceEquals(crawlClaimOwner, owner), crawlClaimItem == item))\n\t\t\t\treturn;"));
			var planner = Planner();
			var claim = Section(planner, "bool IBotExpansionTargetProvider.TryClaimCrawlLink(object owner, string item, int cost)", "string IBotExpansionTargetProvider.WantedFrontDefence");
			Assert.That(claim, Does.Contain("if (currentCrawlIntent)\n\t\t\t\t\tTagCrawlClaim(owner, item);"), "the unbounded path tags an accepted crawl claim");
			Assert.That(claim, Does.Contain("else\n\t\t\t\tTagCrawlClaim(owner, item);"), "the allowance path tags only an accepted claim");
			var spent = claim.IndexOf("CrawlAdmissionSpent(mandatoryAdmission)", StringComparison.Ordinal);
			Assert.That(spent, Is.GreaterThan(0));
			Assert.That(claim.IndexOf("TagCrawlClaim(owner, item);", StringComparison.Ordinal), Is.GreaterThan(spent), "a refused claim is never tagged");
			Assert.That(Gate(), Does.Contain("crawlAdmissionId = CrawlAdmissionRule.NextAdmission(crawlAdmissionId);\n\t\t\tcrawlClaimOwner = null;\n\t\t\tcrawlClaimItem = null;"),
				"the next plan drops an unused tag");

			var due = Section(Gate(), "bool CrawlEarlyReplanDue()", "int crawlEarlyDueTick = -1;");
			Assert.That(due, Does.Contain("if (crawlOrderState == CrawlAdmissionRule.OrderNone)\n\t\t\t\tcrawlOrderQueues = null;"), "N4: the ended watch keeps no queue");
		}

		[Test]
		public void ThePauseBoundAndTheCoverRadiusAreLearnedKnobs()
		{
			Assert.That(CrawlAdmissionRule.PauseBoundKnob, Is.EqualTo("crawl.pause_bound_ticks"));
			Assert.That(CrawlAdmissionRule.ClampPauseBoundTicks(0), Is.EqualTo(250));
			Assert.That(CrawlAdmissionRule.ClampPauseBoundTicks(1500), Is.EqualTo(1500));
			Assert.That(CrawlAdmissionRule.ClampPauseBoundTicks(99999), Is.EqualTo(4500), "a learned pause can never hold a refused goal for good");
			Assert.That(CrawlAdmissionRule.FrontCoverRadiusKnob, Is.EqualTo("crawl.front_cover_radius_cells"));
			Assert.That(CrawlAdmissionRule.ClampFrontCoverRadius(1), Is.EqualTo(4));
			Assert.That(CrawlAdmissionRule.ClampFrontCoverRadius(10), Is.EqualTo(10));
			Assert.That(CrawlAdmissionRule.ClampFrontCoverRadius(99), Is.EqualTo(20));

			Assert.That(Planner(), Does.Contain("int CrawlMaxPauseTicks() => CrawlPauseBoundTicksLearned;"));
			Assert.That(Planner(), Does.Contain("var coverRadius = FrontCoverRadiusLearned;"));
			Assert.That(Planner(), Does.Contain("FrontCoverRadiusLearned, Info.FrontCoverMinValue, defences);"), "the expansion refinery defence claim reads the same radius");
			Assert.That(Planner(), Does.Contain("FrontCoverRadiusLearned, Info.FrontCoverMinValue, defences,"), "and so does its pick");
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlPlacementPlan.cs"), Does.Not.Contain("Info.FrontCoverRadiusCells"));
			var knobs = Section(Gate(), "void RefreshCrawlGateKnobs()", "int CrawlPauseBoundTicksLearned");
			Assert.That(knobs, Does.Contain("var pausePrior = BotDifficultyLadder.Scale(Info.CrawlMaxPauseEasiest, Info.CrawlMaxPauseHardest, player, Info.CrawlMaxPauseUnranked);"));
			Assert.That(knobs, Does.Contain("crawlPauseBoundLearned = pausePrior <= 0 ? 0 : RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.PauseBoundKnob, CrawlAdmissionRule.ClampPauseBoundTicks(pausePrior),"));
			Assert.That(knobs, Does.Contain("RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.FrontCoverRadiusKnob, CrawlAdmissionRule.ClampFrontCoverRadius(Info.FrontCoverRadiusCells),"));

			var registry = Source("packaging/learnables.yaml");
			var pause = Section(registry, "\n    crawl.pause_bound_ticks:", "\n    crawl.front_cover_radius_cells:");
			Assert.That(pause, Does.Contain("        rank: 311\n"));
			Assert.That(pause, Does.Contain("        bounds: min=250,max=4500,safety_floor=250,unit=ticks\n"));
			Assert.That(pause, Does.Contain("        prior: 1500\n"));
			var radius = Section(registry, "\n    crawl.front_cover_radius_cells:", "\n    crawl.contest_line_permille:");
			Assert.That(radius, Does.Contain("        rank: 312\n"));
			Assert.That(radius, Does.Contain("        knob: FrontCoverRadiusCells\n"));
			Assert.That(radius, Does.Contain("        bounds: min=4,max=20,safety_floor=4,unit=cells\n"));
			Assert.That(radius, Does.Contain("        prior: 10\n"));
		}

		[Test]
		public void TheParityExemptionIsReadAtTheAimOnlyWithTheRowOn()
		{
			var safety = Safety();
			var master = safety.IndexOf("parityCoverExempt = !CrawlParityTeam.GateApplies(Info.CrawlParityCoverExempt, frontier.HasValue, parityCover, Info.FrontCoverMinValue);", StringComparison.Ordinal);
			var row = safety.IndexOf("if (CrawlCoverAimOn)\n\t\t\t\tparityCoverExempt = ParityCoverExemptAtAim(defences);", StringComparison.Ordinal);
			var floor = safety.IndexOf("if (parityCoverExempt)\n\t\t\t\tparityFloor = 0;", StringComparison.Ordinal);
			Assert.That(master, Is.GreaterThanOrEqualTo(0), "row off: the frontier reading, unchanged");
			Assert.That(row, Is.GreaterThan(master), "row on: the aim reading replaces it");
			Assert.That(floor, Is.GreaterThan(row), "before the floor is lifted");

			Assert.That(Gate(), Does.Contain(
				"return !CrawlParityTeam.GateApplies(Info.CrawlParityCoverExempt, aim.HasValue, aim.HasValue ? FrontCoverValue(aim.Value, defences) : 0, Info.FrontCoverMinValue);"));

			// The rule the wiring feeds: a tower at the frontier (cover there) no longer exempts when the aim has none; cover at the aim does; no aim exempts nothing.
			Assert.That(CrawlParityTeam.GateApplies(true, true, 0, 600), Is.True, "aim uncovered: the parity gate applies");
			Assert.That(CrawlParityTeam.GateApplies(true, true, 600, 600), Is.False, "the link lands inside cover: exempt (R-b intent kept)");
			Assert.That(CrawlParityTeam.GateApplies(true, false, 0, 600), Is.True, "no aim: nothing is exempt");
		}

		[Test]
		public void TheRouteReadingNeverHoldsItOnlyAsksForAnEscort()
		{
			var safety = Safety();
			var ends = safety.IndexOf("threat = Math.Max(threat, threatProviders.MergedThreatAt(crawlTargetEdge.Value));", StringComparison.Ordinal);
			var test = safety.IndexOf("var corridorOn = CrawlAdmissionCorridorOn;\n\t\t\t\tif (threat > 0)", StringComparison.Ordinal);
			var contested = safety.IndexOf("return RefuseSafety($\"front contested (guard {guard} vs {threat})\");", StringComparison.Ordinal);
			var escort = safety.IndexOf("if (corridorOn)\n\t\t\t\t\tRequestCrawlCorridorEscort(frontier.Value, threat, link.Cost, guards, tick);", StringComparison.Ordinal);
			Assert.That(ends, Is.GreaterThanOrEqualTo(0));
			Assert.That(test, Is.GreaterThan(ends), "review ruling B1 (a): the tests that can hold read the threat at the two ends only");
			Assert.That(contested, Is.GreaterThan(test));
			Assert.That(escort, Is.GreaterThan(contested), "the route reading comes after the two ends admitted the link");
			Assert.That(safety, Does.Not.Contain("threat = Math.Max(threat, CrawlCorridorThreat());"), "the route threat is never mixed into the threat that can refuse");

			// The escort request: no refusal, no tower demand, no pause clock.
			var request = Section(Gate(), "void RequestCrawlCorridorEscort(", "bool CrawlCorridorCoverLifts(");
			Assert.That(request, Does.Contain("if (!CrawlAdmissionRule.CorridorBeyondEnds(endsThreat, corridor))\n\t\t\t\treturn;"));
			Assert.That(request, Does.Contain("if (source == CrawlAdmissionRule.SourceCorridorEscort)\n\t\t\t\tprotectionRequests.Add(new BotProtectionRequest(frontier,"));
			Assert.That(request, Does.Contain("NoteCrawlAdmissionSource(source, corridor);"), "logged: the DEV row crawl_admission shows decided_by");
			Assert.That(request, Does.Not.Contain("RefuseSafety").And.Not.Contain("safetyThreatRefused").And.Not.Contain("wantedFrontDefence").And.Not.Contain("frontDefenceCell"));

			Assert.That(CrawlAdmissionRule.CorridorBeyondEnds(0, 900), Is.True, "threat on the route only");
			Assert.That(CrawlAdmissionRule.CorridorBeyondEnds(900, 900), Is.False, "the ends already tested this much");
			Assert.That(CrawlAdmissionRule.CorridorBeyondEnds(0, 0), Is.False);
			Assert.That(CrawlAdmissionRule.CorridorSource(0, 900, 110), Is.EqualTo(CrawlAdmissionRule.SourceCorridorEscort));
			Assert.That(CrawlAdmissionRule.CorridorSource(990, 900, 110), Is.EqualTo(CrawlAdmissionRule.SourceCorridorGuarded));

			var read = Section(Gate(), "int CrawlCorridorThreat()", "void RequestCrawlCorridorEscort(");
			Assert.That(read, Does.Contain("if (Target == null || crawlRouteSearch == null || crawlRouteGoal != Target.Value.Index)\n\t\t\t\treturn 0;"), "no route for this target: nothing added");
			Assert.That(read, Does.Contain("var index = CrawlAdmission.SampleIndex(crawlRouteBestAttached, path.Count, nodes, k);"), "the same nodes the DEV row crawl_admission samples");
			Assert.That(read, Does.Contain("max = Math.Max(max, threatProviders.MergedRecentThreatAt(path[index], memory));"), "the fog-honest merged threat grid, recent memory only");
			Assert.That(read, Does.Not.Contain("world.Actors").And.Not.Contain("FindActorsInCircle"), "no world scan");
		}

		[Test]
		public void CoverAtTheAimLiftsTheGuardTestOnlyWithBothRows()
		{
			var safety = Safety();
			var uncovered = safety.IndexOf("return RefuseSafety($\"front uncovered ({cover}<{Info.FrontCoverMinValue})\");", StringComparison.Ordinal);
			var lift = safety.IndexOf("if (corridorOn && CrawlCorridorCoverLifts(threat, defences))\n\t\t\t\t\t{\n\t\t\t\t\t\tNoteCrawlAdmissionSource(CrawlAdmissionRule.SourceAimCover, 0);\n\t\t\t\t\t\treturn true;", StringComparison.Ordinal);
			var guard = safety.IndexOf("if (!FrontGuardAdmits(guard, threat, Info.FrontGuardPercent))", StringComparison.Ordinal);
			Assert.That(uncovered, Is.GreaterThanOrEqualTo(0));
			Assert.That(lift, Is.GreaterThan(uncovered), "the front-defence demand of an uncovered frontier still comes first");
			Assert.That(guard, Is.GreaterThan(lift));

			var lifts = Section(Gate(), "bool CrawlCorridorCoverLifts(", "\n\t}\n}");
			Assert.That(lifts, Does.Contain("if (!CrawlCoverAimOn || !crawlTargetEdge.HasValue)\n\t\t\t\treturn false;"), "cover at the frontier never lifts it: no relaxation of master without crawl_cover_aim");

			// The pure rule: cover at the aim lifts the corridor test; without cover the guard must outweigh the corridor threat.
			Assert.That(CrawlAdmissionRule.CoveredAtAim(new Inputs(900, 0, 110, 600, 600, false, 0, 0)), Is.True);
			Assert.That(CrawlAdmissionRule.CoveredAtAim(new Inputs(900, 0, 110, 599, 600, false, 0, 0)), Is.False);
			Assert.That(CrawlAdmissionRule.CoveredAtAim(new Inputs(900, 0, 110, 9999, 0, false, 0, 0)), Is.False, "cover min 0 = cover is not used");
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(900, 0, 110, 0, 600, false, 0, 0)), Is.EqualTo(CrawlAdmissionRule.Corridor));
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(900, 0, 110, 600, 600, false, 0, 0)), Is.EqualTo(CrawlAdmissionRule.Admit));
		}

		[Test]
		public void TheRouteReadingCountsOnlyRecentMemory()
		{
			// Review ruling B1 (b): a learned recency window, so one old sighting decays out of the reading.
			Assert.That(Planner(), Does.Contain("public readonly int CrawlCorridorMemoryTicks = 1500;"));
			Assert.That(Gate(), Does.Contain(
				"corridorMemoryTicks = RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.MemoryTicksKnob, CrawlAdmissionRule.ClampMemoryTicks(Info.CrawlCorridorMemoryTicks),\n\t\t\t\t\t\tCrawlAdmissionRule.MinMemoryTicks, CrawlAdmissionRule.MaxMemoryTicks);"));
			Assert.That(CrawlAdmissionRule.MemoryTicksKnob, Is.EqualTo("crawl.corridor_memory_ticks"));
			Assert.That(CrawlAdmissionRule.ClampMemoryTicks(0), Is.EqualTo(250));
			Assert.That(CrawlAdmissionRule.ClampMemoryTicks(30000), Is.EqualTo(7500));

			var registry = Source("packaging/learnables.yaml");
			var row = Section(registry, "\n    crawl.corridor_memory_ticks:", "\n    crawl.pause_bound_ticks:");
			Assert.That(row, Does.Contain("        rank: 310\n"));
			Assert.That(row, Does.Contain("        knob: CrawlCorridorMemoryTicks\n"));
			Assert.That(row, Does.Contain("        bounds: min=250,max=7500,safety_floor=250,unit=ticks\n"));
			Assert.That(row, Does.Contain("        prior: 1500\n"));

			// The providers: region memory by the region's newest sighting, scout danger marks by the mark's age. A provider without an age answers with the plain reading.
			var seam = Source("mods/CA/Traits/BotModules/IBotRegionThreatProvider.cs");
			Assert.That(seam, Does.Contain("int RememberedEnemyThreatAt(CPos cell, int maxAgeTicks) => RememberedEnemyThreatAt(cell);"));
			Assert.That(seam, Does.Contain("threat = Math.Max(threat, provider.RememberedEnemyThreatAt(cell, maxAgeTicks));"));
			var master = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(master, Does.Contain("if (index < enemyRegions.Length && RecentRegion(enemyRegions[index], tick, maxAgeTicks))"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs"), Does.Contain(
				"return dangerByRegion.TryGetValue(index, out var mark) && world.WorldTick - mark.Tick <= maxAgeTicks ? DangerAt(index) : 0;"));

			var old = new RegionMemory.Region { ArmyValue = 900, LastSeenTick = 1000 };
			Assert.That(MasterAiBotModule.RecentRegion(old, 2500, 1500), Is.True, "exactly at the window");
			Assert.That(MasterAiBotModule.RecentRegion(old, 2501, 1500), Is.False, "one tick past it: unknown, the old sighting has decayed out");
			Assert.That(MasterAiBotModule.RecentRegion(null, 0, 1500), Is.False);
		}

		[Test]
		public void TheDevRowNamesWhatDecided()
		{
			// Review N1/N4: decided_by (none, ends, aim_cover = the loosening, corridor_guarded, corridor_escort) is part of the row key, so each change writes a row.
			var row = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlAdmission.cs");
			Assert.That(row, Does.Contain("var key = field + \"|\" + verdict + \"|\" + deciding + \"|\" + crawlAdmissionSource;"));
			Assert.That(row, Does.Contain(".Str(\"decided_by\", crawlAdmissionSource)"));
			Assert.That(row, Does.Contain(".Int(\"corridor_recent\", crawlAdmissionCorridorRecent)"));
			Assert.That(row, Does.Contain(".Int(\"corridor_memory_ticks\", corridorMemoryTicks)"));
			Assert.That(Safety(), Does.Contain("safetyParityRefused = false;\n\t\t\tcrawlFrontPaceRefused = false;\n\t\t\tNoteCrawlAdmissionSource(CrawlAdmissionRule.SourceNone, 0);"), "all gate decision state resets at each pass");
			Assert.That(Safety(), Does.Contain("NoteCrawlAdmissionSource(CrawlAdmissionRule.SourceEnds, 0);"));
		}

		[Test]
		public void TheSampleCountIsALearnedKnobWithARegistryRow()
		{
			Assert.That(Planner(), Does.Contain("public readonly int CrawlCorridorSampleNodes = 8;"));
			Assert.That(Gate(), Does.Contain(
				"corridorNodes = RefineryLearn.Resolve(RefineryKnobs, CrawlAdmissionRule.SampleNodesKnob, CrawlAdmissionRule.ClampSampleNodes(Info.CrawlCorridorSampleNodes),\n\t\t\t\t\t\tCrawlAdmissionRule.MinSampleNodes, CrawlAdmissionRule.MaxSampleNodes);"));
			Assert.That(CrawlAdmissionRule.SampleNodesKnob, Is.EqualTo("crawl.corridor_sample_nodes"));

			var registry = Source("packaging/learnables.yaml");
			var row = Section(registry, "\n    crawl.corridor_sample_nodes:", "\n    crawl.corridor_memory_ticks:");
			Assert.That(row, Does.Contain("        knob: CrawlCorridorSampleNodes\n"));
			Assert.That(row, Does.Contain("        bounds: min=4,max=16,safety_floor=4,unit=nodes\n"));
			Assert.That(row, Does.Contain("        prior: 8\n"));
			Assert.That(CrawlAdmissionRule.MinSampleNodes, Is.EqualTo(4));
			Assert.That(CrawlAdmissionRule.MaxSampleNodes, Is.EqualTo(16));
		}
	}
}
