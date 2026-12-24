#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// NW-REGRESS-01 fix 1 (USER 11-28; rows unit_afford_weight, harv_paygo, mcv_paygo): no unit is excluded for its price (an affordable one weighs x2), harvesters are always built, a rebuild MCV always starts,
	// an expansion MCV starts only with 1000 credits in hand, at most one MCV in production, a harvester before the MCV; plus the DEV crawl-want line. Each row is off in code and armed only in the generic block.
	[TestFixture]
	public sealed class McvPaygo01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string UnitBuilder = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs";
		const string Paygo = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs";

		// ---- the MCV: rebuild always, expansion at 1000, at most one ----

		[Test]
		public void ARebuildMcvStartsWithNoCashAtAll()
		{
			Assert.That(McvPaygoCA.McvAdmits(true, false, 0, 0, 1000, false), Is.True, "no yard: a rebuild is always allowed, 0 cash");
			Assert.That(McvPaygoCA.McvAdmits(true, false, 0, 120, 1000, false), Is.True);
		}

		[Test]
		public void AnExpansionMcvStartsOnlyWithTheCashInHand()
		{
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 999, 1000, true), Is.False, "below 1000: refused");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 1000, 1000, true), Is.True, "at 1000: ordered with a long site");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 4650, 1000, true), Is.True, "a bank far below the 4650 price is no longer the test");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 0, 1000, true), Is.False);
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 1, -50, true), Is.True, "a negative learned value clamps to 0");
			Assert.That(McvPaygoCA.ExpansionCashPrior, Is.EqualTo(1000));
		}

		[Test]
		public void AnExpansionMcvAlsoNeedsALongSiteButARebuildStillBypassesThatGate()
		{
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 1000, 1000, false), Is.False, "cash alone is not an expansion opportunity");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 1000, 1000, true), Is.True);
			Assert.That(McvPaygoCA.McvAdmits(true, false, 0, 0, 1000, false), Is.True, "ordinary rebuild remains unconditional");
			Assert.That(McvPaygoCA.McvAdmits(true, false, 1, 0, 1000, false), Is.False, "one-MCV limit still applies to rebuilds");

			var unitBuilder = Source(Paygo);
			Assert.That(unitBuilder, Does.Contain("var hasLongMcvOpportunity = !hasYard\n\t\t\t\t|| player.PlayerActor.TraitsImplementing<IBotMcvExpansionOpportunityProvider>().Any(p => p.HasLongMcvOpportunity());"));
			Assert.That(unitBuilder, Does.Contain("McvExpansionCashNow(), hasLongMcvOpportunity, !McvNoCashOn)"));
		}

		[Test]
		public void McvPaygoNoCashDropsTheCashTermOnlyForAnExpansion()
		{
			// MCV-PAYGO-CASH-01 (PROD-R06-01): under mcv_paygo_no_cash the expansion MCV needs the live opportunity, not the cash; the other checks stay.
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 0, 1000, true, cashGate: false), Is.True, "an expansion with the opportunity starts at 0 cash");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 0, 1000, false, cashGate: false), Is.False, "the opportunity is still required");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 1, 0, 1000, true, cashGate: false), Is.False, "one MCV in production still refuses");
			Assert.That(McvPaygoCA.McvAdmits(true, false, 0, 0, 1000, false, cashGate: false), Is.True, "a rebuild is unchanged");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 999, 1000, true), Is.False, "the default (switch off in code) keeps the cash term");
		}

		[Test]
		public void AtMostOneMcvIsInProductionAndOnlyMcvTypesQualify()
		{
			Assert.That(McvPaygoCA.McvAdmits(true, false, 1, 9999, 1000, false), Is.False, "one is already in a queue (rebuild)");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 1, 9999, 1000, true), Is.False, "one is already in a queue (expansion)");
			Assert.That(McvPaygoCA.McvAdmits(false, false, 0, 9999, 1000, false), Is.False, "not an MCV type");

			var p = Source(Paygo);
			Assert.That(p, Does.Contain("McvPaygoCA.McvAdmits(true, hasYard, inQueues, CashLedger.Bank(playerResources), McvExpansionCashNow(), hasLongMcvOpportunity, !McvNoCashOn)"));
			Assert.That(p, Does.Contain("inQueues = McvPaygoCA.McvInProduction(inQueues, world.WorldTick - mcvStartTick, McvOrderLatencyTicks);"), "an order of the last ticks counts as in production");
			Assert.That(p, Does.Contain("break; // at most one MCV in production"));
			Assert.That(Source(UnitBuilder), Does.Contain("mcvStartTick = now;"), "the rebuild start counts too");
		}

		// ---- the affordable weight: x2, never excluded ----

		[Test]
		public void AnAffordableUnitWeighsDoubleAndAnExpensiveOneStaysInTheDraw()
		{
			Assert.That(McvPaygoCA.Affordable(300, 300), Is.True, "price equal to the cash is affordable");
			Assert.That(McvPaygoCA.Affordable(301, 300), Is.False);
			Assert.That(McvPaygoCA.Affordable(0, 0), Is.True, "a free unit always is");
			Assert.That(McvPaygoCA.AffordWeight(10.0, true, 200), Is.EqualTo(20.0).Within(1e-9), "affordable: x2");
			Assert.That(McvPaygoCA.AffordWeight(10.0, false, 200), Is.EqualTo(10.0).Within(1e-9), "expensive: x1, still possible");
			Assert.That(McvPaygoCA.AffordWeight(10.0, false, 200), Is.GreaterThan(0.0), "never excluded");
			Assert.That(McvPaygoCA.AffordPercentPrior, Is.EqualTo(200));
		}

		[Test]
		public void TheLearnedMultiplierIsClampedAndNeverLowersAnAffordableWeight()
		{
			Assert.That(McvPaygoCA.ClampAffordPercent(0), Is.EqualTo(100));
			Assert.That(McvPaygoCA.ClampAffordPercent(-300), Is.EqualTo(100));
			Assert.That(McvPaygoCA.ClampAffordPercent(250), Is.EqualTo(250));
			Assert.That(McvPaygoCA.ClampAffordPercent(99999), Is.EqualTo(500));
			Assert.That(McvPaygoCA.AffordWeight(7.0, true, 0), Is.EqualTo(7.0).Within(1e-9), "a seed below neutral never lowers the weight");
		}

		[Test]
		public void TheWeightIsTheLastStepOnTheRollWeightsAndTheRowOffKeepsTheCoreLiftItself()
		{
			var p = Source(Paygo);
			var core = p.IndexOf("affordLiftCore != null ? affordLiftCore(weights) : weights", StringComparison.Ordinal);
			var mult = p.IndexOf("McvPaygoCA.AffordWeight(lifted[i], yes, percent)", StringComparison.Ordinal);
			Assert.That(core, Is.GreaterThan(0));
			Assert.That(mult, Is.GreaterThan(core), "the multiplier runs after the core lift (and so after the army-brain and counter terms the weights already carry)");
			Assert.That(p, Does.Contain("if (!UnitAffordOn)\n\t\t\t\treturn core;"), "row off: the core lift delegate itself, the draw is unchanged");

			var u = Source(UnitBuilder);
			var coreArmed = u.IndexOf("var coreLift = CoreFocusOn ? coreLiftCached ??= RollCoreLift : null;", StringComparison.Ordinal);
			var lift = u.IndexOf("coreLift = ComposeAffordLift(coreLift);", StringComparison.Ordinal);
			Assert.That(coreArmed, Is.GreaterThan(0));
			Assert.That(lift, Is.GreaterThan(coreArmed), "the core lift is armed first, the affordable lift wraps it");
			Assert.That(lift, Is.LessThan(u.IndexOf("UnitPickArbiter.Decide(fractions, biases, counterPcts", lift, StringComparison.Ordinal)));
		}

		[Test]
		public void EveryUnitCashGateReadsTheSameZeroCostUnderTheRow()
		{
			var u = Source(UnitBuilder);
			Assert.That(u, Does.Contain("var cost = admission.GateCost;\n\t\t\t\t\t// NW-REGRESS-01 fix 1 (row unit_afford_weight): the price leaves the gates (cost 0); it is a roll weight now (ChooseRollUnit). The order still reserves the full price below.\n\t\t\t\t\tcost = UnitGateCost(cost);"),
				"the fill loop's afford, reserve and depth gates read the zero cost");
			Assert.That(u, Does.Contain("var cost = UnitGateCost(admission.GateCost);"), "the affordable-pool keep mask reads the same cost");
			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.AdmitOne.cs"), Does.Contain("admission = UnitAdmission(admission);"), "the core forecast too");
			Assert.That(Source(Paygo), Does.Contain("UnitPickArbiter.Admission UnitAdmission(UnitPickArbiter.Admission admission) => UnitAffordOn ? admission with { GateCost = 0 } : admission;"));
			Assert.That(Source(Paygo), Does.Contain("int UnitGateCost(int admittedCost) => UnitAffordOn ? 0 : admittedCost;"));
			Assert.That(Source(Paygo), Does.Contain("int RequestGateCost(ProductionQueue queue, ActorInfo info) => UnitGateCost(Cost(queue, info));"));
		}

		// ---- the harvester: always built, before the MCV ----

		[Test]
		public void AHarvesterIsDueAtZeroCashUnderTheRowAndNotWithoutIt()
		{
			Assert.That(HarvesterTarget.Due(0, 0, 3, 0, 0), Is.True, "harv_paygo passes a minimum of 0: due at 0 cash");
			Assert.That(HarvesterTarget.Due(0, 0, 3, 0, 300), Is.False, "the row-off bar of 300 holds it");
			Assert.That(HarvesterTarget.Due(2, 1, 3, 0, 0), Is.False, "at the target nothing more is due");
			Assert.That(HarvesterTarget.OverCap(3, 1, 4), Is.True, "the over-cap guard stays");

			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs"), Does.Contain("HarvPaygoOn ? 0 : Info.HarvesterTargetMinCash"));
		}

		[Test]
		public void AHarvesterTakesTheSharedSlotBeforeTheMcvAndNeitherIsBlocked()
		{
			// one shared single-slot queue: the harvester takes it, the MCV waits for the next visit
			Assert.That(McvPaygoCA.CheapestFree(new[] { 1 }, new[] { 4920 }), Is.EqualTo(0), "the harvester gets the only free queue");
			Assert.That(McvPaygoCA.CheapestFree(new[] { 0 }, new[] { 4920 }), Is.EqualTo(-1), "its slot is used up: the MCV gets none and waits");

			// two queues: the MCV takes the other one
			Assert.That(McvPaygoCA.CheapestFree(new[] { 0, 1 }, new[] { 4920, 4650 }), Is.EqualTo(1));
			Assert.That(McvPaygoCA.CheapestFree(new[] { 1, 1 }, new[] { 4920, 4650 }), Is.EqualTo(1), "the cheapest free queue");
			Assert.That(McvPaygoCA.CheapestFree(new[] { 1, 1 }, new[] { 4650, 4650 }), Is.EqualTo(0), "ties keep the earlier queue");
			Assert.That(McvPaygoCA.CheapestFree(Array.Empty<int>(), Array.Empty<int>()), Is.EqualTo(-1));

			// the order in the pass: harvester target, MCV rebuild, then the request step; all before the pause votes
			var u = Source(UnitBuilder);
			var harvester = u.IndexOf("if (harvesterFirst && HarvesterTargetOn)", StringComparison.Ordinal);
			var rebuild = u.IndexOf("if (McvRebuildOn)\n\t\t\t\tTryRebuildMcv(bot);", StringComparison.Ordinal);
			var requests = u.IndexOf("TryServePaygoRequests(bot);", StringComparison.Ordinal);
			Assert.That(harvester, Is.GreaterThan(0));
			Assert.That(rebuild, Is.GreaterThan(harvester), "the harvester target runs before the MCV rebuild");
			Assert.That(requests, Is.GreaterThan(rebuild));
			Assert.That(requests, Is.LessThan(u.IndexOf("rp.PauseUnitProduction", requests, StringComparison.Ordinal)), "the paygo requests run before the pause votes");
			Assert.That(u, Does.Contain("var harvesterFirst = HarvPaygoOn;"), "row off: the original order");
			Assert.That(u, Does.Contain("if (HarvesterTargetOn)\n\t\t\t\tTryServeHarvesterTarget(bot);"), "the original call stays; under the row it meets the 25-tick throttle");

			// inside the request step the harvester loop is before the MCV loop, and neither test reads a price, the reserve, a share or a pause vote
			var p = Source(Paygo);
			var start = p.IndexOf("void TryServePaygoRequests(IBot bot)", StringComparison.Ordinal);
			var body = p.Substring(start, p.IndexOf("bool TryStartPaygoRequest(", start, StringComparison.Ordinal) - start);
			Assert.That(body.IndexOf("harvesterTypes.Contains(intent.Name)", StringComparison.Ordinal), Is.GreaterThan(0));
			Assert.That(body.IndexOf("McvPaygoAdmitsNow(intent.Name)", StringComparison.Ordinal), Is.GreaterThan(body.IndexOf("harvesterTypes.Contains(intent.Name)", StringComparison.Ordinal)));
			foreach (var gate in new[] { "Affords", "ReserveAdmits", "ShouldBuild", "UnitDelays", "UnitIntervals", "ProductionMinCashRequirement", "GetUnitsToBuildForCategory", "PauseUnitProduction" })
				Assert.That(body, Does.Not.Contain(gate), $"the paygo request step skips {gate}");

			Assert.That(body, Does.Contain("HarvesterTargetOn && HarvesterOverCap(intent.Name)"), "the over-cap guard stays (Orchestrator ruling)");
			Assert.That(p, Does.Contain("PaygoNoteStart(best);"), "a started order takes its slot for the other");
			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs"), Does.Contain("PaygoNoteStart(best);"));
		}

		[Test]
		public void TheBatchIsSeededWithTheSlotsTheRecoveryStartsAlreadyTookInTheSameVisit()
		{
			// one factory, one free slot: the MCV rebuild (or a harvester) started earlier in this visit took it before the pass's batch existed
			var queue = new object();
			var batch = new ProducerServiceBatch(500);
			Assert.That(batch.SlotsFree(queue, 1), Is.EqualTo(1), "unseeded, the slot still looks free to the request scan and to the roll (the regression)");
			Assert.That(UnitProducerServiceCA.SlotAvailable(1, batch.PendingOf(queue)), Is.True);

			batch.Reserve(queue, 0); // SeedBatchWithPaygoStarts
			Assert.That(batch.SlotsFree(queue, 1), Is.EqualTo(0), "the request scan (batch.SlotsFree) sees the slot taken");
			Assert.That(UnitProducerServiceCA.SlotAvailable(1, batch.PendingOf(queue)), Is.False, "the unit roll's slot loop sees it taken");
			Assert.That(batch.PendingOf(queue), Is.EqualTo(1), "the roll's held count (queued + pending) includes it");
			Assert.That(batch.BankLeft, Is.EqualTo(500), "a paygo start reserves no cash from the bank");
			Assert.That(batch.Affords(500), Is.True);
			Assert.That(batch.SlotsFree(new object(), 1), Is.EqualTo(1), "a sibling queue is untouched");

			// two starts in one queue (a two-slot factory) take two slots
			var twin = new object();
			var second = new ProducerServiceBatch(0);
			second.Reserve(twin, 0);
			second.Reserve(twin, 0);
			Assert.That(second.SlotsFree(twin, 2), Is.EqualTo(0));
		}

		[Test]
		public void TheSeedRunsAfterEveryRecoveryStartAndBeforeTheFirstBatchConsumer()
		{
			var u = Source(UnitBuilder);
			var rebuild = u.IndexOf("if (McvRebuildOn)\n\t\t\t\tTryRebuildMcv(bot);", StringComparison.Ordinal);
			var requests = u.IndexOf("TryServePaygoRequests(bot);", StringComparison.Ordinal);
			var create = u.IndexOf("var batch = FairService ? new ProducerServiceBatch(CashLedger.Bank(playerResources)) : null;\n\t\t\t\tSeedBatchWithPaygoStarts(batch);", StringComparison.Ordinal);
			var firstConsumer = u.IndexOf("if (BuildUnit(bot, intent, batch))", StringComparison.Ordinal);
			Assert.That(rebuild, Is.GreaterThan(0));
			Assert.That(create, Is.GreaterThan(requests), "seeded after the rebuild, the target and the paygo request steps");
			Assert.That(requests, Is.GreaterThan(rebuild));
			Assert.That(firstConsumer, Is.GreaterThan(create), "and before the external request scan and every category visit");

			var p = Source(Paygo);
			var start = p.IndexOf("void SeedBatchWithPaygoStarts(ProducerServiceBatch batch)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var body = p.Substring(start, 420);
			Assert.That(body, Does.Contain("if (batch == null || paygoPendingTick != world.WorldTick)"), "this visit's notes only, and no batch with fair service off");
			Assert.That(body, Does.Contain("batch.Reserve(pair.Key, 0);"), "a slot, no cash");

			// the HARV-01 step takes the same ledger into account and notes its start under either row
			var h = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs");
			Assert.That(h, Does.Contain("!queue.Enabled || PaygoFreeSlots(queue) <= 0)"));
			Assert.That(h, Does.Contain("if (HarvPaygoOn || McvPaygoOn)\n\t\t\t\tPaygoNoteStart(best);"));
		}

		[Test]
		public void TheExternalRequestPathSkipsTheFullPriceAndKeepsTheMcvDelayOnlyWithAYard()
		{
			var u = Source(UnitBuilder);
			Assert.That(u, Does.Contain("var paygoHarvester = IsPaygoHarvesterRequest(name);"));
			Assert.That(u, Does.Contain("var mcvIdentity = !paygoHarvester && IsPaygoMcvRequest(name);"));
			Assert.That(u, Does.Contain("var route = McvPaygoCA.Route(paygoHarvester, mcvIdentity, mcvIdentity && McvPaygoAdmitsNow(name));"));
			Assert.That(u, Does.Contain("var paygoMcv = route == McvPaygoCA.RequestRoute.PaygoMcv;"));
			Assert.That(u, Does.Contain("if (!RequestShouldBuild(name, paygoHarvester, paygoMcv))"), "BuildUnit's veto: a paygo name skips the paygo gates; a paygo MCV keeps its delay only with a construction yard (MCV-DELAY-01)");
			Assert.That(u, Does.Contain("var paygo = paygoHarvester || paygoMcv;"));
			Assert.That(u, Does.Contain("LiveFreeSlots, q => RequestGateCost(q, actorInfo), paygo || B6On || CashReserveRemovalOn, batch, ReserveAdmits);"), "BuildUnit's queue pick is the shared McvPaygoCA.PickRequestQueue: a paygo name skips the afford and reserve tests");
			Assert.That(u, Does.Not.Contain("batch.Affords(Cost(q, actorInfo))"), "the request path no longer reads the full price directly");
			Assert.That(u, Does.Not.Contain("batch.SlotsFree(q, LiveFreeSlots(q)) > 0"), "no second, inline queue pick beside the shared one");
			var pick = Source("mods/CA/Traits/BotModules/BotModuleLogic/McvPaygoCA.cs");
			Assert.That(pick, Does.Contain("if (batch.SlotsFree(queue, liveFreeSlots(queue)) <= 0)"));
			Assert.That(pick, Does.Contain("if (batch.Affords(cost) && reserveAdmits(batch, cost))"));
			var p = Source(Paygo);
			var start = p.IndexOf("bool RequestShouldBuild(", StringComparison.Ordinal);
			var body = p.Substring(start, p.IndexOf("// Before the pause votes", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Contain("if (paygoMcv)\n\t\t\t\treturn !McvPaygoCA.PaygoMcvDelayed(HasConstructionYard(), UnitDelayRunning(name), BuildingDelayRunning(name));"), "an admitted MCV skips the paygo gates; its delay holds it only with a yard");
			Assert.That(body, Does.Contain("return !(HarvesterTargetOn && HarvesterOverCap(name));"), "a paygo harvester keeps only the over-cap guard");
			Assert.That(body, Does.Contain("return ShouldBuild(name, true);"), "every other name, and every name with the rows off, takes the original test");
		}

		// ---- ruling: harvesters and MCVs are always buildable, bank below the reserve or not ----

		[Test]
		public void ABankBelowTheReserveStillLetsAHarvesterAndARebuildMcvThroughButNotARegularUnit()
		{
			const int bank = 100, reserveLine = 600;

			// a regular unit (even at the zero gate cost of unit_afford_weight) is held by the flat reserve line and by the unpaid-queue overhang
			Assert.That(CashLedger.UnitReserveAdmits(bank, 0, 0, reserveLine), Is.False, "bank 100 < reserve 600: a regular unit waits");
			Assert.That(CashLedger.UnitReserveAdmits(5000, 0, 0, reserveLine), Is.True);
			Assert.That(CashLedger.UnitReserveAdmits(5000, 4900, 0, reserveLine), Is.False, "the unpaid-queue overhang holds a regular unit");
			Assert.That(CashLedger.UnitDepthAdmits(bank, 5000, 0), Is.False);

			// a harvester (no minimum) and a rebuild MCV (no yard) pass at the same bank and under the same overhang
			Assert.That(HarvesterTarget.Due(0, 0, 3, bank, 0), Is.True, "a harvester below the target is due at bank 100");
			Assert.That(McvPaygoCA.McvAdmits(true, false, 0, bank, 1000, false), Is.True, "a rebuild MCV passes at bank 100");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, bank, 1000, true), Is.False, "the expansion MCV is the one exception: it needs 1000");
		}

		[Test]
		public void NoPaygoStepReadsTheReserveTheOverhangOrAShareGate()
		{
			var ub = Source(UnitBuilder);
			string Body(string text, string from, string to)
			{
				var s = text.IndexOf(from, StringComparison.Ordinal);
				Assert.That(s, Is.GreaterThan(0), from);
				return text.Substring(s, text.IndexOf(to, s, StringComparison.Ordinal) - s);
			}

			var rebuild = Body(ub, "void TryRebuildMcv(IBot bot)", "void ServeUpgradeQueues(IBot bot)");
			var harvester = Body(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs"), "void TryServeHarvesterTarget(IBot bot)", "AIUtils.BotDebug");
			var requests = Body(Source(Paygo), "void TryServePaygoRequests(IBot bot)", "bool TryStartPaygoRequest(");
			foreach (var (name, body) in new[] { ("TryRebuildMcv", rebuild), ("TryServeHarvesterTarget", harvester), ("TryServePaygoRequests", requests) })
				foreach (var gate in new[] { "ReserveAdmits", "UnpaidQueuedCost", "UnitDepthAdmits", "Affords", "GetUnitsToBuildForCategory", "PauseUnitProduction", "ProductionMinCashRequirement" })
					Assert.That(body, Does.Not.Contain(gate), $"{name} never reads {gate}");
		}

		// ---- the rows: off in code, armed only in the generic block, registered ----

		[Test]
		public void TheRowsAreRegisteredAndOffInCode()
		{
			var ids = Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.NwPaygo.cs");
			foreach (var id in new[] { "unit_afford_weight", "harv_paygo", "mcv_paygo", "mcv_paygo_no_cash" })
			{
				Assert.That(ids, Does.Contain($"\"{id}\""));
				Assert.That(System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z][a-z0-9]*(_[a-z0-9]+)+$"), Is.True);
			}

			var u = Source(UnitBuilder);
			Assert.That(u, Does.Contain("public readonly bool UnitAffordWeight = false;"));
			Assert.That(u, Does.Contain("public readonly bool HarvPaygo = false;"));
			Assert.That(u, Does.Contain("public readonly bool McvPaygo = false;"));
			Assert.That(u, Does.Contain("public readonly bool McvPaygoNoCash = false;"));
			Assert.That(u, Does.Contain("public readonly int UnitAffordWeightPercent = 200;"));
			Assert.That(u, Does.Contain("public readonly int McvExpansionCash = 1000;"));

			var p = Source(Paygo);
			Assert.That(p, Does.Contain("bool UnitAffordOn => switchesActive && Info.UnitAffordWeight && !ablateUnitAfford.Off(player, AblationIds.UnitAffordWeight);"));
			Assert.That(p, Does.Contain("bool HarvPaygoOn => switchesActive && Info.HarvPaygo && !ablateHarvPaygo.Off(player, AblationIds.HarvPaygo);"));
			Assert.That(p, Does.Contain("bool McvPaygoOn => switchesActive && Info.McvPaygo && !ablateMcvPaygo.Off(player, AblationIds.McvPaygo);"));
			Assert.That(p, Does.Contain("bool McvNoCashOn => switchesActive && Info.McvPaygoNoCash && !ablateMcvNoCash.Off(player, AblationIds.McvPaygoNoCash);"));
		}

		[Test]
		public void TheRowsShipOffInTheGenericBlockWithTheirValueFieldsAndClassicHasNone()
		{
			// The maintainer's 12-04 playtest baseline (master 9bde7e494) arms the three rows in the generic block only; they were listed false before (RC1, Leader ruling 12-01).
			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var blocks = player.Where(n => n.Key.StartsWith("UnitBuilderBotModuleCA@", StringComparison.Ordinal)).ToArray();
			foreach (var key in new[] { "UnitAffordWeight", "HarvPaygo", "McvPaygo", "McvPaygoNoCash" })
			{
				var listed = blocks.Where(b => b.Value.Nodes.Any(x => x.Key == key)).ToArray();
				Assert.That(listed.Length, Is.EqualTo(1), $"{key} is listed in exactly one block");
				Assert.That(listed[0].Key, Is.EqualTo("UnitBuilderBotModuleCA@generic"));
				Assert.That(listed[0].Value.Nodes.Single(x => x.Key == key).Value.Value, Is.EqualTo("true"), $"{key} is armed in the generic block");
				Assert.That(blocks.Count(b => b.Value.Nodes.Any(x => x.Key == key && x.Value.Value == "true")), Is.EqualTo(1), $"{key} is armed nowhere but the generic block");
				Assert.That(listed[0].Value.Nodes.Single(x => x.Key == "SwitchCondition").Value.Value, Is.EqualTo("genericbot"));
			}

			var generic = blocks.Single(b => b.Key == "UnitBuilderBotModuleCA@generic").Value.Nodes;
			Assert.That(generic.Single(x => x.Key == "UnitAffordWeightPercent").Value.Value, Is.EqualTo("200"));
			Assert.That(generic.Single(x => x.Key == "McvExpansionCash").Value.Value, Is.EqualTo("1000"));

			var classic = blocks.Single(b => b.Key == "UnitBuilderBotModuleCA@classic").Value.Nodes;
			foreach (var key in new[] { "UnitAffordWeight", "UnitAffordWeightPercent", "HarvPaygo", "McvPaygo", "McvExpansionCash", "McvPaygoNoCash" })
				Assert.That(classic.Any(x => x.Key == key), Is.False, $"classic carries no {key}");
		}

		// ---- Sol FIX_STATIC 2c0cd0b4: a recognised MCV that is not admitted WAITS, it never takes the ordinary zero-gate-cost path ----

		sealed class FakeQueue
		{
			public int LiveFree = 1;
		}

		/// <summary>
		/// One external construction-MCV request through BuildUnit's fair-service decision, wired from the SAME production helpers BuildUnit calls and in the same order: identity, admission (McvAdmits over
		/// McvInProduction), Route, the deferral, the shared PickRequestQueue on a real ProducerServiceBatch, then the emit bookkeeping (batch slot, the shared MCV start stamp). unit_afford_weight armed = the
		/// ordinary gate cost is 0. Two queues that can build the MCV (a free sibling slot). BuildUnit's call order is pinned against the source below.
		/// </summary>
		sealed class FairRequestModel
		{
			public bool McvRowOn = true, UnitAffordArmed = true, HasYard = true, HasLongSite = true;
			public int Cash, McvInQueues, Now = 5000, McvStartTick = int.MinValue / 2, ExpansionCash = 1000;
			public const int FullPrice = 4650;
			public readonly FakeQueue Main = new(), Sibling = new();
			public ProducerServiceBatch Batch;
			public int McvOrders;

			public void NewVisit() => Batch = new ProducerServiceBatch(Cash);

			// the reserve line of the ordinary gate, met: this is the ordinary path with every other test passing, as in Sol's counterexample
			public static bool ReserveMet(ProducerServiceBatch batch, int cost) => CashLedger.UnitReserveAdmits(batch.BankLeft, 0, cost, 0);

			public bool RequestMcv()
			{
				var identity = McvRowOn;
				var inProduction = McvPaygoCA.McvInProduction(McvInQueues, Now - McvStartTick, 30);
				var admitted = identity && McvPaygoCA.McvAdmits(true, HasYard, inProduction, Cash, ExpansionCash, !HasYard || HasLongSite);
				var route = McvPaygoCA.Route(false, identity, admitted);
				if (route == McvPaygoCA.RequestRoute.DeferMcv)
					return false; // BuildUnit returns false before any ordinary routing: the request stays queued

				var paygo = route == McvPaygoCA.RequestRoute.PaygoMcv;
				var queue = McvPaygoCA.PickRequestQueue(new[] { Main, Sibling }, q => q.LiveFree, q => UnitAffordArmed ? 0 : FullPrice, paygo, Batch, ReserveMet);
				if (queue == null)
					return false;

				McvOrders++;
				Batch.Reserve(queue, FullPrice);
				if (paygo)
					McvStartTick = Now; // the stamp every MCV start path sets
				return true;
			}
		}

		[TestCase(0)]
		[TestCase(1)]
		[TestCase(999)]
		public void AnExpansionMcvBelowTheCashEmitsNothingEvenWithAFreeSiblingSlotAndTheZeroGateCost(int cash)
		{
			var m = new FairRequestModel { Cash = cash };
			m.NewVisit();
			Assert.That(m.RequestMcv(), Is.False, "expansion below 1000: the request waits");
			Assert.That(m.McvOrders, Is.EqualTo(0));
			Assert.That(m.Main.LiveFree + m.Sibling.LiveFree, Is.EqualTo(2), "no slot was taken");

			// the regression witness: the routing before the fix (a denied MCV = identity false) is the Ordinary route, and the ordinary pick at the zero gate cost DOES return a queue
			Assert.That(McvPaygoCA.Route(false, false, false), Is.EqualTo(McvPaygoCA.RequestRoute.Ordinary));
			Assert.That(McvPaygoCA.PickRequestQueue(new[] { m.Main, m.Sibling }, q => q.LiveFree, q => 0, false, m.Batch, FairRequestModel.ReserveMet), Is.Not.Null,
				"the fall-through the review found: an ordinary pick starts it");
		}

		[Test]
		public void ALegalExpansionRequestAtTheCashEmitsExactlyOnceAndASecondOneThisVisitEmitsNothing()
		{
			var m = new FairRequestModel { Cash = 1000 };
			m.NewVisit();
			Assert.That(m.RequestMcv(), Is.True, "at 1000: ordered");
			Assert.That(m.McvOrders, Is.EqualTo(1));
			Assert.That(m.RequestMcv(), Is.False, "a second MCV request in the same visit: the first is in production");
			Assert.That(m.McvOrders, Is.EqualTo(1));

			m.Now += 29;
			Assert.That(m.RequestMcv(), Is.False, "still inside the latency window");
			m.Now += 5;
			m.McvInQueues = 1; // by now the order is in the queue scan
			Assert.That(m.RequestMcv(), Is.False, "one is in a queue");
			Assert.That(m.McvOrders, Is.EqualTo(1));
		}

		[Test]
		public void AnotherMcvQueuedOrStartedThisVisitEmitsNothingWhateverTheCash()
		{
			var queued = new FairRequestModel { Cash = 9999, McvInQueues = 1 };
			queued.NewVisit();
			Assert.That(queued.RequestMcv(), Is.False, "expansion, one queued");
			Assert.That(queued.McvOrders, Is.EqualTo(0));

			var queuedRebuild = new FairRequestModel { Cash = 0, HasYard = false, McvInQueues = 1 };
			queuedRebuild.NewVisit();
			Assert.That(queuedRebuild.RequestMcv(), Is.False, "rebuild, one queued");
			Assert.That(queuedRebuild.McvOrders, Is.EqualTo(0));

			// started this visit by ANOTHER path (the rebuild step or the paygo request step stamp the same tick)
			var stamped = new FairRequestModel { Cash = 9999 };
			stamped.McvStartTick = stamped.Now;
			stamped.NewVisit();
			Assert.That(stamped.RequestMcv(), Is.False, "started this visit");
			stamped.McvStartTick = stamped.Now - 29;
			Assert.That(stamped.RequestMcv(), Is.False, "started 29 ticks ago");
			Assert.That(stamped.McvOrders, Is.EqualTo(0));
			stamped.McvStartTick = stamped.Now - 30;
			Assert.That(stamped.RequestMcv(), Is.True, "the stamp expired and nothing is in a queue: the order never landed, so a new one is legal");
		}

		[Test]
		public void StaleExpansionIntentWaitsUntilALongSiteIsAvailable()
		{
			var queued = new FairRequestModel { Cash = 1000, HasLongSite = false };
			queued.NewVisit();
			Assert.That(queued.RequestMcv(), Is.False);
			Assert.That(queued.McvOrders, Is.EqualTo(0));

			queued.HasLongSite = true;
			Assert.That(queued.RequestMcv(), Is.True, "the existing queued request becomes admissible when an opportunity is observed");
		}

		[Test]
		public void PlannerAppliesTheLongSiteGateToDemandReservationsAndFinalHandoffs()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var teamExpand = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs");
			Assert.That(planner, Does.Contain("LongMcvFieldEligible(field, reservationCenters, activeCrawl)"), "one reservation snapshot per synchronous field scan");
			Assert.That(planner, Does.Contain("activeCrawl = ActiveCrawlField();"), "the active crawl gate is evaluated once per synchronous scan");
			Assert.That(planner, Does.Contain("var freeLongFieldCount = FreeLongMcvFields().Count();"), "demand needs the count, not a result array");
			Assert.That(planner, Does.Contain("LongMcvFieldEligible(field, McvReservationCenters(exceptMcvId), ActiveCrawlField());"), "final handoff still reads current reservations");
			Assert.That(planner, Does.Contain("if (!LongMcvFieldEligible(f, mcv.ActorID))"), "the final legacy destination revalidates short/parked/reserved fields");
			Assert.That(planner, Does.Contain("if (YardFieldBlocked(mcv, f.Center))"), "the per-MCV arrival park is an additional veto");
			Assert.That(planner, Does.Contain("McvLongSiteEligible(hops, Info.McvMinHops, IsShortCrawlField(field.Center, x?.Anchors ?? ownYardCells)"), "EXPAND-FIX-01: the anchors are the own yards unless F1 adds the allied ones");
			Assert.That(planner, Does.Contain("bool IBotMcvExpansionOpportunityProvider.HasLongMcvOpportunity()"));
			Assert.That(planner, Does.Contain("ownYardCells = yardCells;"), "range anchors are refreshed even when FieldCoverage is off");
			Assert.That(planner, Does.Contain("bool LongMcvSiteAvailable(CPos center) => LongMcvCenterEligible(center) && !ActiveMcvSiteReserved(center);"), "team opportunities also exclude already leased MCV destinations");
			Assert.That(teamExpand, Does.Contain("PublicExpansionAtlas().Where(s => LongMcvSiteAvailable(s.Center)"), "atlas reservations use the same range and active-lease boundary");
			Assert.That(teamExpand, Does.Contain("if (!LongMcvCenterEligible(site) || ActiveMcvSiteReserved(site, mcv.ActorID))"), "saved team targets are revalidated against other MCV reservations before assignment");
			Assert.That(teamExpand, Does.Contain("RevalidatePendingExpansionSites(registry);"));
			Assert.That(teamExpand, Does.Contain("if (PendingReservationUsable(registry, pending))"), "pending claims require an exact live ownership witness");
			Assert.That(teamExpand, Does.Contain("ReleasePendingClaim(registry, pending);"), "release only the request's own claim");
			Assert.That(teamExpand, Does.Contain("registry.Claims.TryAdd((player, replacement)"), "never overwrite another claim when acquiring a replacement");
			Assert.That(teamExpand, Does.Contain("expansionPending[i] = pending with { X = replacement.X, Y = replacement.Y };"), "the pending request is rebound only after a replacement is found");
		}

		[Test]
		public void ARebuildMcvEmitsOnceAtZeroCashAndADeferredExpansionStartsWhenTheCashArrives()
		{
			var rebuild = new FairRequestModel { Cash = 0, HasYard = false };
			rebuild.NewVisit();
			Assert.That(rebuild.RequestMcv(), Is.True, "no yard: a rebuild at 0 cash");
			Assert.That(rebuild.RequestMcv(), Is.False);
			Assert.That(rebuild.McvOrders, Is.EqualTo(1));

			var expansion = new FairRequestModel { Cash = 999 };
			expansion.NewVisit();
			Assert.That(expansion.RequestMcv(), Is.False, "waits at 999");
			expansion.Cash = 1000;
			expansion.NewVisit();
			Assert.That(expansion.RequestMcv(), Is.True, "the same request starts when the cash reaches 1000");
			Assert.That(expansion.McvOrders, Is.EqualTo(1));
		}

		[Test]
		public void WithTheRowOffAnMcvTakesTheOrdinaryRouteAndTheOriginalFullPriceTest()
		{
			var poor = new FairRequestModel { McvRowOn = false, UnitAffordArmed = false, Cash = 999 };
			poor.NewVisit();
			Assert.That(poor.RequestMcv(), Is.False, "original: the full price 4650 never meets a bank of 999");
			var rich = new FairRequestModel { McvRowOn = false, UnitAffordArmed = false, Cash = 5000 };
			rich.NewVisit();
			Assert.That(rich.RequestMcv(), Is.True, "original: an affordable MCV starts through the ordinary pick");
			Assert.That(McvPaygoCA.Route(false, false, false), Is.EqualTo(McvPaygoCA.RequestRoute.Ordinary));
			Assert.That(McvPaygoCA.Route(false, false, true), Is.EqualTo(McvPaygoCA.RequestRoute.Ordinary), "identity false (row off) never routes to paygo");
		}

		[Test]
		public void TheRouteTableSeparatesIdentityFromAdmission()
		{
			Assert.That(McvPaygoCA.Route(true, false, false), Is.EqualTo(McvPaygoCA.RequestRoute.PaygoHarvester));
			Assert.That(McvPaygoCA.Route(true, true, true), Is.EqualTo(McvPaygoCA.RequestRoute.PaygoHarvester), "a harvester is never an MCV route");
			Assert.That(McvPaygoCA.Route(false, true, true), Is.EqualTo(McvPaygoCA.RequestRoute.PaygoMcv));
			Assert.That(McvPaygoCA.Route(false, true, false), Is.EqualTo(McvPaygoCA.RequestRoute.DeferMcv), "recognised and not admitted: it waits");
			Assert.That(McvPaygoCA.Route(false, false, false), Is.EqualTo(McvPaygoCA.RequestRoute.Ordinary));
			Assert.That(McvPaygoCA.Route(false, false, true), Is.EqualTo(McvPaygoCA.RequestRoute.Ordinary));
		}

		[Test]
		public void TheMcvInProductionCountAddsOneInsideTheLatencyWindow()
		{
			Assert.That(McvPaygoCA.McvInProduction(0, 0, 30), Is.EqualTo(1), "started this tick");
			Assert.That(McvPaygoCA.McvInProduction(0, 29, 30), Is.EqualTo(1));
			Assert.That(McvPaygoCA.McvInProduction(0, 30, 30), Is.EqualTo(0));
			Assert.That(McvPaygoCA.McvInProduction(1, 5, 30), Is.EqualTo(2));
			Assert.That(McvPaygoCA.McvInProduction(2, int.MaxValue, 30), Is.EqualTo(2), "a stamp that never happened adds nothing");
			Assert.That(McvPaygoCA.McvInProduction(-3, 100, 30), Is.EqualTo(0), "a negative count clamps");
		}

		[Test]
		public void TheSharedQueuePickEqualsTheOriginalInlinePredicateOverTheWholeGrid()
		{
			var checkedCases = 0;
			foreach (var bank in new[] { 0, 100, 5000 })
				foreach (var cost in new[] { 0, 100, 4650 })
					foreach (var paygo in new[] { false, true })
						foreach (var reserve in new[] { false, true })
							foreach (var taken in new[] { 0, 1, 2 })
							{
								var queues = new[] { new FakeQueue { LiveFree = 0 }, new FakeQueue { LiveFree = 1 }, new FakeQueue { LiveFree = 2 } };
								var batch = new ProducerServiceBatch(bank);
								for (var i = 0; i < taken; i++)
									batch.Reserve(queues[1 + (i % 2)], 0);

								bool Reserve(ProducerServiceBatch b, int c) => reserve;

								// the inline predicate BuildUnit carried before this commit
								var original = queues.FirstOrDefault(q => batch.SlotsFree(q, q.LiveFree) > 0 && (paygo || batch.Affords(cost) && Reserve(batch, cost)));
								var shared = McvPaygoCA.PickRequestQueue(queues, q => q.LiveFree, q => cost, paygo, batch, Reserve);
								Assert.That(ReferenceEquals(shared, original), Is.True, $"bank={bank} cost={cost} paygo={paygo} reserve={reserve} taken={taken}");
								checkedCases++;
							}

			Assert.That(checkedCases, Is.EqualTo(3 * 3 * 2 * 2 * 3));
		}

		[Test]
		public void BuildUnitDefersADeniedMcvBeforeAnyOrdinaryRoutingAndEveryMcvStartStampsTheSameTick()
		{
			var u = Source(UnitBuilder);
			var start = u.IndexOf("bool BuildUnit(IBot bot, BuildIntent intent, ProducerServiceBatch batch = null)", StringComparison.Ordinal);
			var body = u.Substring(start, u.IndexOf("// U1: a request that can never be served", start, StringComparison.Ordinal) - start);
			var route = body.IndexOf("var route = McvPaygoCA.Route(", StringComparison.Ordinal);
			var defer = body.IndexOf("if (route == McvPaygoCA.RequestRoute.DeferMcv)", StringComparison.Ordinal);
			var loop = body.IndexOf("foreach (var buildableInfo in actorInfo.TraitInfos<BuildableInfo>())", StringComparison.Ordinal);
			var veto = body.IndexOf("RequestShouldBuild(", StringComparison.Ordinal);
			var pick = body.IndexOf("McvPaygoCA.PickRequestQueue(", StringComparison.Ordinal);
			var emit = body.IndexOf("EmitIntentProduction(bot, queue.Actor, intent);", StringComparison.Ordinal);
			Assert.That(route, Is.GreaterThan(0));
			Assert.That(defer, Is.GreaterThan(route));
			Assert.That(loop, Is.GreaterThan(defer), "the deferral is before the queue loop, in fair and legacy mode alike");
			Assert.That(veto, Is.GreaterThan(loop));
			Assert.That(pick, Is.GreaterThan(veto));
			Assert.That(emit, Is.GreaterThan(pick));

			var block = body.Substring(defer, loop - defer);
			Assert.That(block, Does.Contain("\"mcv_deferred\""));
			Assert.That(block, Does.Contain("return false;"));
			Assert.That(block, Does.Not.Contain("EmitIntentProduction"), "a deferred MCV emits nothing");
			Assert.That(block, Does.Not.Contain("batch."), "and reserves nothing");

			// the emit of an admitted MCV stamps the same tick as the other two MCV start paths; no other write of the stamp exists
			Assert.That(body, Does.Contain("if (paygoMcv)\n\t\t\t\t\t\tmcvStartTick = world.WorldTick;"));
			Assert.That(u, Does.Contain("mcvStartTick = now; // mcv_paygo"), "the rebuild step stamps it");
			Assert.That(Source(Paygo), Does.Contain("mcvStartTick = world.WorldTick;\n\t\t\t\t\t\tAIUtils.BotDebug(\"AI: {0} decided to build {1}: construction MCV request, pay-as-you-go (mcv_paygo).\""), "the paygo request step stamps it");
			var writes = System.Text.RegularExpressions.Regex.Matches(u + Source(Paygo) + Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs"), @"\bmcvStartTick = (now|world\.WorldTick);").Count;
			Assert.That(writes, Is.EqualTo(3), "rebuild step, paygo request step, BuildUnit: one stamp, three writers");
		}

		[Test]
		public void TheMcvIdentityReadsOnlyTheRowAndTheTypesNeverTheCashOrTheQueues()
		{
			var p = Source(Paygo);
			var start = p.IndexOf("bool IsPaygoMcvRequest(string name)", StringComparison.Ordinal);
			var body = p.Substring(start, p.IndexOf("/// <summary>mcv_paygo ADMISSION", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Contain("if (!McvPaygoOn)\n\t\t\t\treturn false;"), "row off: no identity, so every name keeps the original route");
			Assert.That(body, Does.Contain("return types != null && types.Contains(name);"));
			foreach (var read in new[] { "GetCashAndResources", "CashLedger.Bank", "AllQueued", "ActorsWithTrait", "ActorsHavingTrait", "mcvStartTick" })
				Assert.That(body, Does.Not.Contain(read), $"identity is not admission: it never reads {read}");

			Assert.That(p, Does.Contain("if (!IsPaygoMcvRequest(name))\n\t\t\t\treturn false;"), "admission starts from the identity");
		}

		// ---- the DEV crawl-want line ----

		[Test]
		public void TheWantOffReasonAgreesWithTheWantOverTheWholeInputGrid()
		{
			var count = 0;
			foreach (var drive in new[] { false, true })
				foreach (int? hops in new int?[] { null, -1, 0, 1, 3, 12 })
					foreach (var claimable in new[] { 0, 1, 2 })
						foreach (var link in new[] { false, true })
						{
							var wanted = ExpansionPlannerBotModule.LinkBuildingWanted(drive, hops, claimable, link);
							var reason = ExpansionPlannerBotModule.LinkWantOffReason(drive, hops, claimable, link);
							Assert.That(reason == "wanted", Is.EqualTo(wanted), $"drive={drive} hops={hops} claimable={claimable} link={link} reason={reason}");
							count++;
						}

			Assert.That(count, Is.EqualTo(2 * 6 * 3 * 2));
		}

		[Test]
		public void TheWantOffReasonNamesTheFirstFailingTerm()
		{
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(false, 5, 0, true), Is.EqualTo("drive_crawl_off"));
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(true, 5, 0, false), Is.EqualTo("no_link_building"));
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(true, null, 0, true), Is.EqualTo("no_target_field"));
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(true, 0, 0, true), Is.EqualTo("target_in_reach"));
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(true, 4, 2, true), Is.EqualTo("claimable_anchors_in_reach"));
			Assert.That(ExpansionPlannerBotModule.LinkWantOffReason(true, 4, 0, true), Is.EqualTo("wanted"));
		}

		[Test]
		public void TheCrawlWantOffLineIsDevOnlyThrottledAndInsideTheOffBranch()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var branch = planner.IndexOf("if (!LinkBuildingWanted(Info.DriveBaseCrawl, Target?.Hops, crawlRefineryBlocks, link.Info != null))", StringComparison.Ordinal);
			Assert.That(branch, Is.GreaterThan(0));
			var call = planner.IndexOf("LinkWantOffLog(Target?.Hops, crawlRefineryBlocks, link.Info?.Name);", branch, StringComparison.Ordinal);
			Assert.That(call, Is.GreaterThan(branch));
			Assert.That(call, Is.LessThan(planner.IndexOf("frontSafety.ResetCorridor();", branch, StringComparison.Ordinal)), "logged before the early return");

			Assert.That(planner, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid LinkWantOffLog("), "the call vanishes from a release build");
			var start = planner.IndexOf("void LinkWantOffLog(", StringComparison.Ordinal);
			var body = planner.Substring(start, 1400);
			Assert.That(body, Does.Contain("#if CAMEO_DEV_LOGGING"));
			Assert.That(body, Does.Contain("reason == lastLinkWantOffReason && now < nextLinkWantOffLogTick"), "logged on a reason change and otherwise at most once per period");
			Assert.That(body, Does.Contain("nextLinkWantOffLogTick = now + 1500;"));
			Assert.That(body, Does.Contain("CRAWL-WANT off, reason {reason}, hops"));
		}
	}
}
