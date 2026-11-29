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
			Assert.That(McvPaygoCA.McvAdmits(true, false, 0, 0, 1000), Is.True, "no yard: a rebuild is always allowed, 0 cash");
			Assert.That(McvPaygoCA.McvAdmits(true, false, 0, 120, 1000), Is.True);
		}

		[Test]
		public void AnExpansionMcvStartsOnlyWithTheCashInHand()
		{
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 999, 1000), Is.False, "below 1000: refused");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 1000, 1000), Is.True, "at 1000: ordered");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 4650, 1000), Is.True, "a bank far below the 4650 price is no longer the test");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 0, 1000), Is.False);
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, 1, -50), Is.True, "a negative learned value clamps to 0");
			Assert.That(McvPaygoCA.ExpansionCashPrior, Is.EqualTo(1000));
		}

		[Test]
		public void AtMostOneMcvIsInProductionAndOnlyMcvTypesQualify()
		{
			Assert.That(McvPaygoCA.McvAdmits(true, false, 1, 9999, 1000), Is.False, "one is already in a queue (rebuild)");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 1, 9999, 1000), Is.False, "one is already in a queue (expansion)");
			Assert.That(McvPaygoCA.McvAdmits(false, false, 0, 9999, 1000), Is.False, "not an MCV type");

			var p = Source(Paygo);
			Assert.That(p, Does.Contain("McvPaygoCA.McvAdmits(true, hasYard, inQueues, playerResources.GetCashAndResources(), McvExpansionCashNow())"));
			Assert.That(p, Does.Contain("inQueues++; // an MCV order of the last ticks has not reached the queue scan yet"), "an order of the last ticks counts as in production");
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
			var create = u.IndexOf("var batch = FairService ? new ProducerServiceBatch(playerResources.GetCashAndResources()) : null;\n\t\t\t\tSeedBatchWithPaygoStarts(batch);", StringComparison.Ordinal);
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
		public void TheExternalRequestPathSkipsTheFullPriceForAPaygoName()
		{
			var u = Source(UnitBuilder);
			Assert.That(u, Does.Contain("var paygoHarvester = IsPaygoHarvesterRequest(name);"));
			Assert.That(u, Does.Contain("var paygoMcv = !paygoHarvester && McvPaygoAdmitsNow(name);"));
			Assert.That(u, Does.Contain("if (!RequestShouldBuild(name, paygoHarvester, paygoMcv))"), "BuildUnit's veto: a paygo name skips every delay, interval, limit, share and cap test");
			Assert.That(u, Does.Contain("var paygo = paygoHarvester || paygoMcv;"));
			Assert.That(u, Does.Contain("(paygo ||"), "BuildUnit's queue pick: a paygo name skips the afford and reserve tests");
			Assert.That(u, Does.Contain("batch.Affords(RequestGateCost(q, actorInfo))"));
			Assert.That(u, Does.Contain("ReserveAdmits(batch, RequestGateCost(q, actorInfo))"));
			Assert.That(u, Does.Not.Contain("batch.Affords(Cost(q, actorInfo))"), "the request path no longer reads the full price directly");
			var p = Source(Paygo);
			var start = p.IndexOf("bool RequestShouldBuild(", StringComparison.Ordinal);
			var body = p.Substring(start, p.IndexOf("// Before the pause votes", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Contain("if (paygoMcv)\n\t\t\t\treturn true;"), "an admitted MCV skips every test");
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
			Assert.That(McvPaygoCA.McvAdmits(true, false, 0, bank, 1000), Is.True, "a rebuild MCV passes at bank 100");
			Assert.That(McvPaygoCA.McvAdmits(true, true, 0, bank, 1000), Is.False, "the expansion MCV is the one exception: it needs 1000");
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
			foreach (var id in new[] { "unit_afford_weight", "harv_paygo", "mcv_paygo" })
			{
				Assert.That(ids, Does.Contain($"\"{id}\""));
				Assert.That(System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z][a-z0-9]*(_[a-z0-9]+)+$"), Is.True);
			}

			var u = Source(UnitBuilder);
			Assert.That(u, Does.Contain("public readonly bool UnitAffordWeight = false;"));
			Assert.That(u, Does.Contain("public readonly bool HarvPaygo = false;"));
			Assert.That(u, Does.Contain("public readonly bool McvPaygo = false;"));
			Assert.That(u, Does.Contain("public readonly int UnitAffordWeightPercent = 200;"));
			Assert.That(u, Does.Contain("public readonly int McvExpansionCash = 1000;"));

			var p = Source(Paygo);
			Assert.That(p, Does.Contain("bool UnitAffordOn => switchesActive && Info.UnitAffordWeight && !ablateUnitAfford.Off(player, AblationIds.UnitAffordWeight);"));
			Assert.That(p, Does.Contain("bool HarvPaygoOn => switchesActive && Info.HarvPaygo && !ablateHarvPaygo.Off(player, AblationIds.HarvPaygo);"));
			Assert.That(p, Does.Contain("bool McvPaygoOn => switchesActive && Info.McvPaygo && !ablateMcvPaygo.Off(player, AblationIds.McvPaygo);"));
		}

		[Test]
		public void OnlyTheGenericBlockArmsTheRowsAndClassicHasNone()
		{
			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var blocks = player.Where(n => n.Key.StartsWith("UnitBuilderBotModuleCA@", StringComparison.Ordinal)).ToArray();
			foreach (var key in new[] { "UnitAffordWeight", "HarvPaygo", "McvPaygo" })
			{
				var armed = blocks.Where(b => b.Value.Nodes.Any(x => x.Key == key && x.Value.Value == "true")).ToArray();
				Assert.That(armed.Length, Is.EqualTo(1), $"{key} is armed in exactly one block");
				Assert.That(armed[0].Key, Is.EqualTo("UnitBuilderBotModuleCA@generic"));
				Assert.That(armed[0].Value.Nodes.Single(x => x.Key == "SwitchCondition").Value.Value, Is.EqualTo("genericbot"));
			}

			var generic = blocks.Single(b => b.Key == "UnitBuilderBotModuleCA@generic").Value.Nodes;
			Assert.That(generic.Single(x => x.Key == "UnitAffordWeightPercent").Value.Value, Is.EqualTo("200"));
			Assert.That(generic.Single(x => x.Key == "McvExpansionCash").Value.Value, Is.EqualTo("1000"));

			var classic = blocks.Single(b => b.Key == "UnitBuilderBotModuleCA@classic").Value.Nodes;
			foreach (var key in new[] { "UnitAffordWeight", "UnitAffordWeightPercent", "HarvPaygo", "McvPaygo", "McvExpansionCash" })
				Assert.That(classic.Any(x => x.Key == key), Is.False, $"classic carries no {key}");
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
			var branch = planner.IndexOf("if (!LinkBuildingWanted(Info.DriveBaseCrawl, Target?.Hops, claimableAnchorsInReach, link.Info != null))", StringComparison.Ordinal);
			Assert.That(branch, Is.GreaterThan(0));
			var call = planner.IndexOf("LinkWantOffLog(Target?.Hops, claimableAnchorsInReach, link.Info?.Name);", branch, StringComparison.Ordinal);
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
