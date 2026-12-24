#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// UPGRADE-GATE-01 (ARMY_SIZE_RCA_01 cause 2; ChatGPT S2 section 7). The pure rule is driven directly; the source pins tie it to the upgrade service,
	// the switch (off in code, armed in @generic), the ablation row, the learned knobs and the decision log.
	[TestFixture]
	public sealed class UpgradeGate01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Unit() => Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");

		static string Glue() => Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.UpgradeGate.cs");

		static string Log() => Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs");

		static string Ai() => Source("packaging/ai.yaml");

		// The replay of the RCA: three 5000-credit upgrades ordered within 3 ticks at 249 credits in the bank.
		[Test]
		public void TheRcaDroughtStartsNoPaidUpgrade()
		{
			var affordable = UpgradeGateCA.Affordable(spendable: 249, commitments: 0, reserve: 1500);
			Assert.That(UpgradeGateCA.Verdict(5000, 0, true, true, 8000, 3000, affordable), Is.EqualTo(UpgradeGateCA.CashFloor));
		}

		[Test]
		public void AFreeItemIsNeverHeld()
		{
			Assert.That(UpgradeGateCA.Verdict(0, 5, true, false, 0, 3000, -100000), Is.EqualTo(UpgradeGateCA.Open));
			Assert.That(UpgradeGateCA.Verdict(-1, 5, true, true, 0, 3000, -100000), Is.EqualTo(UpgradeGateCA.Open));
		}

		[Test]
		public void OnePaidItemAtATime()
		{
			Assert.That(UpgradeGateCA.Verdict(500, 1, true, true, 99999, 0, 99999), Is.EqualTo(UpgradeGateCA.OneAtATime));
			Assert.That(UpgradeGateCA.Verdict(500, 0, true, true, 99999, 0, 99999), Is.EqualTo(UpgradeGateCA.Open));
		}

		[Test]
		public void TheArmyFloorHoldsAndAStaleMeasureHoldsButAMissingProviderSkipsTheRule()
		{
			Assert.That(UpgradeGateCA.Verdict(500, 0, true, true, 2999, 3000, 99999), Is.EqualTo(UpgradeGateCA.ArmyFloor));
			Assert.That(UpgradeGateCA.Verdict(500, 0, true, true, 3000, 3000, 99999), Is.EqualTo(UpgradeGateCA.Open));
			Assert.That(UpgradeGateCA.Verdict(500, 0, true, false, -1, 3000, 99999), Is.EqualTo(UpgradeGateCA.ArmyUnmeasured));
			Assert.That(UpgradeGateCA.Verdict(500, 0, false, false, -1, 3000, 99999), Is.EqualTo(UpgradeGateCA.Open));
		}

		// Affordability = spendable - commitments - reserve, and it must cover the FULL cost; nothing else (no income) enters.
		[Test]
		public void AffordabilityIsSpendableMinusCommitmentsMinusReserveAndCoversTheFullCost()
		{
			Assert.That(UpgradeGateCA.Affordable(10000, 2000, 1500), Is.EqualTo(6500));
			Assert.That(UpgradeGateCA.Verdict(6500, 0, true, true, 5000, 3000, 6500), Is.EqualTo(UpgradeGateCA.Open));
			Assert.That(UpgradeGateCA.Verdict(6501, 0, true, true, 5000, 3000, 6500), Is.EqualTo(UpgradeGateCA.CashFloor));

			// negative inputs never raise the result
			Assert.That(UpgradeGateCA.Affordable(-50, 0, 0), Is.EqualTo(0));
			Assert.That(UpgradeGateCA.Affordable(1000, -500, -500), Is.EqualTo(1000));
		}

		[Test]
		public void TheRulesAreCheckedInTheirOrder()
		{
			// in flight beats the army floor, the army floor beats the cash floor
			Assert.That(UpgradeGateCA.Verdict(500, 1, true, true, 0, 3000, 0), Is.EqualTo(UpgradeGateCA.OneAtATime));
			Assert.That(UpgradeGateCA.Verdict(500, 0, true, true, 0, 3000, 0), Is.EqualTo(UpgradeGateCA.ArmyFloor));
		}

		// TECH-UPGRADE-01: a tier unlock is judged again without the army leg; one at a time and cash still hold it
		[Test]
		public void ATierUnlockSkipsTheArmyFloorOnly()
		{
			Assert.That(UpgradeGateCA.Verdict(1500, 0, false, false, 0, 0, 2000), Is.EqualTo(UpgradeGateCA.Open));
			Assert.That(UpgradeGateCA.Verdict(1500, 1, false, false, 0, 0, 2000), Is.EqualTo(UpgradeGateCA.OneAtATime));
			Assert.That(UpgradeGateCA.Verdict(1500, 0, false, false, 0, 0, 1000), Is.EqualTo(UpgradeGateCA.CashFloor));
			Assert.That(Glue(), Does.Contain("if (tierUnlock && verdict == UpgradeGateCA.ArmyFloor && !UpgradeArmyFloorExitOn)\n\t\t\t\tverdict = UpgradeGateCA.Verdict("
				+ "cost, upgradeGatePaidInFlight, false, false, 0, 0, CashReserveRemovalOn ? long.MaxValue : upgradeGateAffordable);"));
		}

		[Test]
		public void AnUnseenOrderIsReleasedOnlyAfterTheTimeout()
		{
			Assert.That(UpgradeGateCA.OutstandingExpired(1000, 1300, 300), Is.False);
			Assert.That(UpgradeGateCA.OutstandingExpired(1000, 1301, 300), Is.True);
		}

		[Test]
		public void TheServiceAsksTheGateBeforeTheChoiceAndRecordsEveryPaidStart()
		{
			var u = Unit();
			var from = u.IndexOf("void ServeUpgradeQueues(IBot bot)", StringComparison.Ordinal);
			var to = u.IndexOf("void TryBuildOpeningDefense(IBot bot)", from, StringComparison.Ordinal);
			var service = u.Substring(from, to - from);

			var begin = service.IndexOf("UpgradeGateBegin(queuedIn, paidQueued);", StringComparison.Ordinal);
			var admit = service.IndexOf("if (gateOn && !UpgradeGateAdmits(item.Name, itemCost, tierUnlock))", StringComparison.Ordinal);
			var choose = service.IndexOf("UpgradeServiceCA.ChooseBelowLimit(candidates", StringComparison.Ordinal);
			var started = service.IndexOf("UpgradeGateStarted(item2.Name, chosen.Cost);", StringComparison.Ordinal);
			var end = service.IndexOf("UpgradeGateEnd();", StringComparison.Ordinal);
			Assert.That(begin, Is.GreaterThan(0), "the facts are read once per visit");
			Assert.That(admit, Is.GreaterThan(begin), "each candidate is judged after the facts are read");
			Assert.That(choose, Is.GreaterThan(admit), "a held item never reaches the choice");
			Assert.That(started, Is.GreaterThan(choose), "every start updates the facts (one at a time inside a visit)");
			Assert.That(end, Is.GreaterThan(started));

			// queued items that still draw cash count as in flight
			Assert.That(service, Does.Contain("if (queued.RemainingCost > 0)\n\t\t\t\t\t\t\tpaidQueued++;"));
			Assert.That(service, Does.Contain("var gateOn = UpgradeGateOn;"));
		}

		[Test]
		public void TheFactsAreReadOnceAndNoIncomeIsCounted()
		{
			var g = Glue();
			Assert.That(g, Does.Contain("upgradeGateSpendable = CashLedger.Bank(playerResources);"));
			Assert.That(g, Does.Contain("upgradeGateCommitments = cashBook.Unpaid(CashScope.All);"), "every queue's unpaid cost, upgrades included");
			Assert.That(g, Does.Contain("RefineryLearn.Resolve(upgradeGateKnobs, \"ub.upg_cash_reserve\", Info.UpgradeGateCashReserve, 0, UpgradeGateReserveMax)"));
			Assert.That(g, Does.Contain("RefineryLearn.Resolve(upgradeGateKnobs, \"ub.upg_army_floor\", Info.UpgradeGateArmyFloor, 0, UpgradeGateArmyFloorMax)"));
			Assert.That(g, Does.Contain("MobileStaticRatioCA.MeasureUsable(upgradeGateArmy.HasSnapshot, upgradeGateArmy.SnapshotTick, now)"));
			Assert.That(g, Does.Contain("upgradeGateArmyApplies = upgradeGateArmy != null && upgradeGateArmy.IsTraitEnabled();"), "a disabled provider is no provider (N2)");
			foreach (var banned in new[] { "Income", "Earned", "Random", "Stopwatch", "QueueOrder" })
				Assert.That(g, Does.Not.Contain(banned), banned);
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInGenericAndHasItsOwnRow()
		{
			Assert.That(AblationIds.UpgradeGate, Is.EqualTo("upg_gate"));
			Assert.That(Unit(), Does.Contain("public readonly bool UpgradeGate = false;"));
			Assert.That(Glue(), Does.Contain("bool UpgradeGateOn => switchesActive && Info.UpgradeGate && !ablateUpgradeGate.Off(player, AblationIds.UpgradeGate);"));

			var ai = Ai();
			var generic = ai.IndexOf("UnitBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			var classic = ai.IndexOf("UnitBuilderBotModuleCA@classic:", StringComparison.Ordinal);
			const string ArmLine = "\t\tUpgradeGate: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(generic).And.LessThan(classic), "armed in the @generic block only");

			// Search past the whole matched line: arm + 1 would still find this line's own "UpgradeGate: true" two characters on.
			Assert.That(ai.IndexOf("UpgradeGate: true", arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");
		}

		[Test]
		public void TheDecisionLogWritesEveryBuyAndChangeOnlyHoldsWithCashAndSpendApart()
		{
			var log = Log();
			var from = log.IndexOf("void NoteUpgradeGate(", StringComparison.Ordinal);
			var body = log.Substring(from, log.IndexOf("public void DescribeSwitches(", from, StringComparison.Ordinal) - from);
			Assert.That(body.IndexOf("if (!DecisionLogOn)", StringComparison.Ordinal), Is.LessThan(body.IndexOf("reason += rule;", StringComparison.Ordinal)),
				"the reason string is joined after the log check");
			Assert.That(body, Does.Contain("forceEmit: rule == null"), "a buy is written every time; a hold is change-only");
			Assert.That(body, Does.Contain(".Long(\"cash\", upgradeGateSpendable)"));
			Assert.That(body, Does.Contain(".Long(\"upgrade_ordered_total\", upgradeGateOrderedTotal)"));
			Assert.That(body, Does.Not.Contain(".Off("), "the log resolves no latch");
			Assert.That(body, Does.Not.Contain("GetCashAndResources"), "the log re-reads nothing the gate decided on");

			var glue = Glue();
			Assert.That(glue, Does.Contain("NoteUpgradeGate(\"buy\", name, cost);"));
			Assert.That(glue, Does.Contain("NoteUpgradeGate(\"hold_\", upgradeGateHeldItem, upgradeGateHeldCost, upgradeGateHeldReason);"));
		}
	}
}
