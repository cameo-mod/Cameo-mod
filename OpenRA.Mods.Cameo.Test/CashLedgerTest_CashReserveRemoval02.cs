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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-03 P2 (a) (CONSOLIDATE_03_P2_DESIGN_02.md): the ONE cash ledger. Wrapper agreement over a grid: every ledger figure equals the old helper.
	// This is not the old-vs-new parity gate (Opus ruling 11-26: OLD build vs NEW build, same seed, the replay order stream and sync hash identical).
	[TestFixture]
	public sealed class CashLedgerTest
	{
		const string Dir = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly int[] Banks = [-500, 0, 1, 299, 300, 1000, 2999, 3000, 3300, 20000];
		static readonly int[] Costs = [0, 1, 300, 1000, 2500];
		static readonly int[] Reserves = [-1, 0, 300, 3300];

		[Test]
		public void WrapperAgreementTheBuildingFiguresEqualTheOldHelpers()
		{
			foreach (var all in new[] { false, true })
				foreach (var bank in Banks)
					foreach (var ordered in Costs)
						Assert.That(CashLedger.BuildingBank(all, bank, ordered), Is.EqualTo(ProdBusyCA.SweepBank(all, bank, ordered)));

			foreach (BaseBuildStage stage in Enum.GetValues(typeof(BaseBuildStage)))
				foreach (var reserve in Reserves)
				{
					var line = CashLedger.BuildingReserve(stage, reserve);
					Assert.That(line, Is.EqualTo(BaseBuildPlanCA.ReserveFor(stage, reserve)));
					foreach (var bank in Banks)
						foreach (var cost in Costs)
						{
							var a = CashLedger.AdmitBuilding(bank, cost, line);
							Assert.That(a.Ok, Is.EqualTo(BaseBuildPlanCA.Affordable(bank, cost, line)), $"{stage} bank {bank} cost {cost} reserve {line}");
							Assert.That(a.Bank, Is.EqualTo(bank));
							Assert.That(a.Reserve, Is.EqualTo(line));
							Assert.That(a.Why, Is.EqualTo(a.Ok ? CashReason.Affordable : bank > 0 ? CashReason.BelowReserve : CashReason.BankEmpty));
						}
				}
		}

		[Test]
		public void WrapperAgreementTheUnitFiguresEqualTheOldHelpers()
		{
			foreach (var excl in new[] { false, true })
				foreach (var lean in new[] { 0.0, 0.5, 0.99, 1.0, 1.5 })
					foreach (var reserve in Reserves)
					{
						var line = CashLedger.UnitReserve(reserve, lean, excl);
						Assert.That(line, Is.EqualTo(ProdBusyCA.UnitReserveLine(excl, RecoverySpendPolicyCA.EffectiveReserve(reserve, lean))));
						foreach (var bank in Banks)
							foreach (var unpaid in new long[] { 0, 1, 1000, 50000 })
								foreach (var cost in Costs)
								{
									Assert.That(CashLedger.UnitReserveAdmits(bank, unpaid, cost, line), Is.EqualTo(RecoverySpendPolicyCA.Admits(
										SpendCommitmentsCA.Available(bank, unpaid), cost, 0, 0, 0, false, RecoverySpendPolicyCA.Admission.General, line)));
									Assert.That(CashLedger.UnitDepthAdmits(bank, unpaid, cost), Is.EqualTo(QueueDepthCA.CashAdmits(bank, unpaid, cost)));
								}
					}
		}

		[Test]
		public void TheLeanOnlyLowersTheReserve()
		{
			// Sonnet condition 2 (for row cl_one_reserve): lean >= 1 (no trailing lead) is the identity, a reserve of 0 stays 0, and no lean raises a line.
			foreach (var reserve in new[] { 0, 1, 300, 1000, 3300 })
			{
				Assert.That(RecoverySpendPolicyCA.EffectiveReserve(reserve, 1.0), Is.EqualTo(reserve));
				Assert.That(RecoverySpendPolicyCA.EffectiveReserve(0, 0.25), Is.EqualTo(0));
				foreach (var lean in new[] { 0.0, 0.25, 0.5, 0.99, 1.0, 2.0 })
					Assert.That(RecoverySpendPolicyCA.EffectiveReserve(reserve, lean), Is.InRange(0, reserve));
			}

			Assert.That(RecoverySpendPolicyCA.EffectiveReserve(-1, 0.5), Is.EqualTo(-1), "unset stays unset (fails closed in the policy)");
		}

		[Test]
		public void OneReserveIsTheOldLineAtNeutralLeanAndOnlyLowersIt()
		{
			// P2 (b) cl_one_reserve: lean 1.0 (row off, or no trailing lead) is the unscaled line exactly; S1-S7 stay 0; any lean is <= the unscaled line.
			foreach (BaseBuildStage stage in Enum.GetValues(typeof(BaseBuildStage)))
				foreach (var reserve in Reserves)
				{
					var old = CashLedger.BuildingReserve(stage, reserve);
					Assert.That(CashLedger.BuildingReserve(stage, reserve, 1.0), Is.EqualTo(old), $"{stage} {reserve}: neutral lean");
					foreach (var lean in new[] { 0.0, 0.25, 0.5, 0.99, 2.0 })
					{
						var leaned = CashLedger.BuildingReserve(stage, reserve, lean);
						Assert.That(leaned, Is.InRange(0, Math.Max(0, old)), $"{stage} {reserve} lean {lean}");
						if (stage < BaseBuildStage.S8ProductionCycle)
							Assert.That(leaned, Is.EqualTo(0));
					}
				}

			Assert.That(CashLedger.BuildingReserve(BaseBuildStage.S10Fractions, 3000, 0.5), Is.EqualTo(1500));
		}

		[Test]
		public void TheOneReserveRowIsWiredDefaultOffAndOnInGeneric()
		{
			var module = Source(Dir + "BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool CashOneReserve = false;"));
			Assert.That(module, Does.Contain("public bool CashOneReserveArmed => Info.CashOneReserve && switchesActive && !ablateCashOneReserve.Off(player, AblationIds.ClOneReserve);"));
			Assert.That(module, Does.Contain("BotPersonalityLeads.Lean(reserveLeadProviders ??= player.PlayerActor.TraitsImplementing<IBotPersonalityLeadProvider>().ToArray(), \"steamroller\");"),
				"the same lean the unit reserve reads");

			var p = Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(p, Does.Contain("ReserveLean = baseBuilder.CashOneReserveArmed ? baseBuilder.ReserveLean() : 1.0,"));

			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.ClOneReserve));
			Assert.That(AblationIds.ClOneReserve, Is.EqualTo("cl_one_reserve"));

			var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging", "ai.yaml")).Replace("\r\n", "\n");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, "\t\tCashOneReserve: true\n").Count, Is.EqualTo(1), "@generic only");
		}

		[Test]
		public void TheCashLedgerRowIsDevOnlyAndObservesOnly()
		{
			var row = Source(Dir + "UnitBuilderBotModuleCA.CashLedgerRow.cs");
			Assert.That(row, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CashRefused(ProducerServiceBatch batch, int cost, bool depthTested, long unpaidLatched)"));
			Assert.That(row, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CashLedgerRow()"));
			Assert.That(row, Does.Contain("var cacheDiff = cached - UnitUnpaidScan();"), "Sonnet condition 1: cache vs a fresh scan");
			Assert.That(row, Does.Not.Contain("QueueOrder"), "observation only");
			Assert.That(row, Does.Not.Contain("BotRng"), "no random draw");

			var u = Source(Dir + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("long UnpaidQueuedCost() => cashBook.Unpaid(UnitUnpaidScope());"), "one figure, cached per world tick in the player's CashBook (CASH-ONE-01 S2)");
			Assert.That(u, Does.Contain("CashLedgerRow(); // CONSOLIDATE-03 P2 (b), DEV only"));
			Assert.That(u, Does.Contain("CashRefused(batch, cost, depthQueue && held > 0, unpaidQueued); // CONSOLIDATE-03 P2 (b), DEV only"));

			var dev = Source("mods/Cameo.Dev/AiPlayerTelemetryDev.Coverage.cs");
			Assert.That(dev, Does.Contain("ObserverRow(owner, \"cash_ledger\", b =>"));
			Assert.That(dev, Does.Contain("AiMatchLogWriter.AppendNumber(b, \"unpaid_cache_diff\", unpaidCacheDiff);"));
		}

		[Test]
		public void TheFoldSitesReadTheLedger()
		{
			var p = Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(p, Does.Contain("Bank = CashLedger.BuildingBank(AllProducersOn, CashLedger.Bank(playerResources), orderedCostThisSweep),"));
			Assert.That(p, Does.Contain("if (!firstRefineryCashPriority && !CashLedger.AdmitStage(s.Paygo, c.Stage, s.Bank, startCost, a6Reserve))"));

			var d = Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Defence.cs");
			Assert.That(d, Does.Contain("var bank = CashLedger.BuildingBank(AllProducersOn, CashLedger.Bank(playerResources), orderedCostThisSweep);"));

			var u = Source(Dir + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("? CashLedger.UnitReserve(botLimits.Info.ProductionCashReserve, BotPersonalityLeads.Lean(leadProviders, \"steamroller\"), UnitReserveExclOn)\n\t\t\t\t: -1;"));
			Assert.That(u, Does.Contain("return CashLedger.UnitReserveAdmits(batch.BankLeft, UnpaidQueuedCost(), cost, line);"));
			Assert.That(u, Does.Contain("&& !(!B6On && depthQueue && held > 0 && !CashLedger.UnitDepthAdmits(batch.BankLeft, unpaidQueued, cost));"));

			// Sonnet note 1 on 72f4359a: the legacy and essentials sweeps read the same ledger bank, so the ledger is the one owner of the building bank.
			var m = Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(m, Does.Not.Contain("ProdBusyCA.SweepBank("));
			// ECON_LOWCASH_01 adds a fourth read, the first-refinery check before the legacy pick; it goes through the ledger too.
			Assert.That(m, Does.Contain("var bankBeforePick = CashLedger.BuildingBank(AllProducersOn, CashLedger.Bank(playerResources), orderedCostThisSweep);"));
			Assert.That(System.Text.RegularExpressions.Regex.Matches(m, @"CashLedger\.BuildingBank\(").Count, Is.EqualTo(4));

			var ledger = Source(Dir + "BotModuleLogic/CashLedger.cs");
			Assert.That(ledger, Does.Not.Contain("GetCashAndResources"), "the ledger snapshots nothing: the caller passes the live bank (Sonnet condition 1)");
		}

		// LANE-IDLE-02 (Orchestrator ruling): a parallel queue is busy when every started item is payment-stalled, even with a free slot.
		[Test]
		public void APayStalledLaneIsBusyAndAProgressingOneIsIdle()
		{
			Assert.That(CashLedger.LaneIsIdle(true, 1, 1, new PayStallCount(1, 1)), Is.False, "a parallel queue with a free slot and one stalled item is busy");
			Assert.That(CashLedger.LaneIsIdle(true, 1, 1, new PayStallCount(1, 0)), Is.True, "one progressing item plus a free slot is idle");
			Assert.That(CashLedger.LaneIsIdle(true, 2, 1, new PayStallCount(2, 1)), Is.True, "one progressing item among two started ones is idle");
			Assert.That(CashLedger.LaneIsIdle(true, 0, 0, new PayStallCount(0, 0)), Is.False, "no free slot is busy");
			Assert.That(QueueForecastCA.FrameCost(true, 100, 100, 10, 5, 0), Is.EqualTo(50));
			Assert.That(QueueForecastCA.FrameCost(true, 100, 100, 10, 1, 0), Is.EqualTo(100), "the last tick pays what is left");
			Assert.That(QueueForecastCA.FrameCost(true, 100, 7, 10, 1, 0), Is.EqualTo(7));
			Assert.That(QueueForecastCA.PaymentStalled(false, true, 50, 49), Is.True, "a bank of 49 cannot pay the frame draw of 50");
			Assert.That(QueueForecastCA.PaymentStalled(false, true, 50, 50), Is.False);
			Assert.That(QueueForecastCA.PaymentStalled(false, true, 0, 0), Is.False, "a zero draw is payable");
			Assert.That(QueueForecastCA.PaymentStalled(true, true, 50, 0), Is.False, "a pay-up-front queue drew at the start");
			Assert.That(QueueForecastCA.PaymentStalled(false, false, 50, 0), Is.False, "an unstarted item is not counted here");

			var u = Source(Dir + "UnitBuilderBotModuleCA.cs");
			var forecast = Source(Dir + "BotModuleLogic/QueueForecastCA.cs");
			var ledgerSrc = Source(Dir + "BotModuleLogic/CashLedger.cs");
			Assert.That(forecast, Does.Contain("public static PayStallCount PayStall(ProductionQueue queue, long bank)"));
			Assert.That(forecast, Does.Contain("if (queue.Info.PayUpFront)"));
			Assert.That(forecast, Does.Contain("if (!item.Started || item.Done || item.Paused)"));
			Assert.That(u, Does.Not.Contain("PayStall(ProductionQueue queue)"), "the local reader is gone: one forecast reader");
			Assert.That(ledgerSrc, Does.Not.Contain("InstallmentStalled"));
			Assert.That(u, Does.Contain("LaneIdleOn ? CashLedger.LaneIsIdle(queue is IHasParallelQueueSlots, held, batch.SlotsFree(queue, LiveFreeSlots(queue)), QueueForecastCA.PayStall(queue, CashLedger.BankLong(playerResources))) : held == 0;"));
		}

		// LANE-IDLE-01 (Orchestrator 12-13): one idle definition. The truth table is the ruling; the call sites are pinned by source text.
		[Test]
		public void TheOneIdleDefinitionAndItsSites()
		{
			Assert.That(CashLedger.LaneIsIdle(parallelSlots: true, heldItems: 2, freeSlots: 1), Is.True, "a parallel lane with a free slot is idle");
			Assert.That(CashLedger.LaneIsIdle(parallelSlots: true, heldItems: 3, freeSlots: 0), Is.False, "a full parallel lane is not");
			Assert.That(CashLedger.LaneIsIdle(parallelSlots: false, heldItems: 0, freeSlots: 1), Is.True, "an empty serial lane is idle");
			Assert.That(CashLedger.LaneIsIdle(parallelSlots: false, heldItems: 1, freeSlots: 1), Is.False, "a serial lane holding an item is not; a serial item on hold for lack of cash (payment-stalled) is busy");

			var u = Source(Dir + "UnitBuilderBotModuleCA.cs");
			var ledger = Source(Dir + "BotModuleLogic/CashLedger.cs");
			Assert.That(ledger, Does.Contain("payment-stalled"), "the LaneIsIdle doc names the payment-stalled case as busy");
			Assert.That(u, Does.Contain("bool IsIdleLane(ProductionQueue queue, int held, ProducerServiceBatch batch) =>"));
			Assert.That(u, Does.Contain("LaneIdleOn ? CashLedger.LaneIsIdle(queue is IHasParallelQueueSlots, queue.AllQueued().Count(), LiveFreeSlots(queue), QueueForecastCA.PayStall(queue, CashLedger.BankLong(playerResources))) : !queue.AllQueued().Any();"));
			Assert.That(u, Does.Contain("bool LaneIdleOn => switchesActive && Info.LaneIdleOne && !ablateLaneIdle.Off(player, AblationIds.ProdBusyLaneIdle);"));
			Assert.That(u, Does.Contain("public readonly bool LaneIdleOne = false;"));
			Assert.That(Source(Dir + "BotModuleLogic/AblationIds.ProdBusy.cs"), Does.Contain("ProdBusyLaneIdle = \"pb_lane_idle\""));
			Assert.That(u, Does.Contain("if (!IsIdleQueue(queue))"));
			Assert.That(u, Does.Contain("if (unit == null && IsIdleLane(queue, held, batch) && IdleQueueFloorOn"));
			Assert.That(u, Does.Contain("if (unit == null && IsIdleLane(queue, held, batch) && UnitMixOn"));
			Assert.That(u, Does.Contain("rejectLog.Pass(queue.Info.Type, IsIdleLane(queue, queue.AllQueued().Count() + batch.PendingOf(queue), batch));"));
			Assert.That(u, Does.Contain("queue = AIUtils.FindQueues(player, pq).FirstOrDefault(q => IsIdleQueue(q)\n\t\t\t\t\t\t\t&& (!CashReserveRemovalOn || (q.BuildableItems().Any(b => b.Name == name)\n\t\t\t\t\t\t\t\t&& CashLedger.AdmitWithoutSaving(q, actorInfo, CashLedger.Bank(playerResources), Cost(q, actorInfo)))));"));
			Assert.That(u, Does.Not.Contain("held == 0 && IdleQueueFloorOn"));
			Assert.That(u, Does.Not.Contain("held == 0 && UnitMixOn"));
			Assert.That(u, Does.Not.Contain("if (queue.AllQueued().Any())"));
			Assert.That(u, Does.Not.Contain("FirstOrDefault(q => !q.AllQueued().Any())"));
		}
	}
}
