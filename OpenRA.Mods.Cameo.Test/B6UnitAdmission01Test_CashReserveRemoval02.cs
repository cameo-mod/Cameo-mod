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

namespace OpenRA.Mods.Cameo.Test
{
	// B6 (M8 addendum 06, 07, 09; Orchestrator binding pins 12-12). Source pins in the style of the other slice tests: each gate's armed guard is present,
	// the switch is default-off and owned by the base builder, and the parts that stay (the S9 need hold with its UnitCapSpare waiver, S10's A6) are still wired.
	// The behavioural pins (two categories at zero cash and below zero; the S9 divergence at the unit cap) need a runtime harness and are not here.
	[TestFixture]
	public sealed class B6UnitAdmission01Test
	{
		const string Base = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";
		const string Unit = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs";
		const string Admit = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.AdmitOne.cs";
		const string Core = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.CoreFocus.cs";
		const string Pipeline = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs";
		const string Defence = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Defence.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void SwitchIsDefaultOffAndOwnedByTheBaseBuilder()
		{
			var baseText = Source(Base);
			Assert.That(baseText, Does.Contain("public readonly bool UnitAdmissionB6 = false;"));
			Assert.That(baseText, Does.Contain("public bool UnitAdmissionB6On => switchesActive && Info.UnitAdmissionB6;"));
			Assert.That(Source(Unit), Does.Contain("bool B6On => baseBuilder != null && baseBuilder.UnitAdmissionB6On;"), "no base builder = off = today");
		}

		[Test]
		public void Gate04UnitReserveLineIsOffOnTheArmedPath()
		{
			Assert.That(Source(Unit), Does.Contain("if (B6On || ablateRecovery.Off(player, AblationIds.Recovery))"));
		}

		[Test]
		public void Gate09AffordTestIsOffOnEveryUnitSite()
		{
			var unit = Source(Unit);
			Assert.That(unit, Does.Contain("var cashAdmits = CashReserveRemovalOn"), "the final pick");
			Assert.That(unit, Does.Contain("return CashLedger.UnitPassAffords(B6On, batch.BankLeft, cost) && ReserveAdmits(batch, cost)"), "the pool filter");
			Assert.That(unit, Does.Contain("paygo || B6On || CashReserveRemovalOn, batch, ReserveAdmits);"), "the external MCV and harvester request (N4 lives here too)");
			Assert.That(Source(Admit), Does.Contain("return CashLedger.UnitPassAffords(B6On, s.Batch.BankLeft, admission.GateCost) && ReserveAdmits(s.Batch, admission.GateCost)"), "the forecast");
		}

		[Test]
		public void Gate14DepthCashIsOffOnEveryUnitSite()
		{
			var unit = Source(Unit);
			Assert.That(unit, Does.Contain("&& !(!B6On && depthQueue && held > 0 && !CashLedger.UnitDepthAdmits(batch.BankLeft, unpaidQueued, cost));"), "the final pick");
			Assert.That(unit, Does.Contain("&& !(!B6On && rollCash.DepthQueue && rollCash.Held > 0"), "the pool filter");
			Assert.That(Source(Admit), Does.Contain("&& !(!B6On && s.DepthQueue && s.Held > 0"), "the forecast");
		}

		[Test]
		public void Gate15CoreFocusBankShareIsARankOnlyOnTheArmedPath()
		{
			Assert.That(Source(Core), Does.Contain("eligible[i] = settled[i] && (B6On || CashReserveRemovalOn || CoreFocus.Affordable(price[i], rollBankLeft, RollParameters.CoreFocusBankPct));"));
		}

		[Test]
		public void Gate16TechLeanBankShareIsNotReadOnTheArmedPath()
		{
			var unit = Source(Unit);
			Assert.That(unit, Does.Contain("RollParameters.TechLeanTopPct, (B6On || CashReserveRemovalOn ? 0 : RollParameters.TechLeanBankPct));"), "the final pick and the pool filter");
			Assert.That(Source(Admit), Does.Contain("RollParameters.TechLeanTopPct, (B6On ? 0 : RollParameters.TechLeanBankPct));"), "the forecast");
		}

		[Test]
		public void Gate17SaturationEndsInsteadOfBreakingOnTheArmedPath()
		{
			var unit = Source(Unit);
			Assert.That(unit, Does.Contain("saturated = false;"));
			Assert.That(unit, Does.Contain("if (!B6On && !CashReserveRemovalOn)"));
		}

		[Test]
		public void Gate18SweepCashStopIsSkippedOnTheArmedAllCategoriesPath()
		{
			Assert.That(Source(Unit), Does.Contain("if (ProdBusyCA.SweepStops(B6On || CashReserveRemovalOn, AllCategoriesOn, saturated, bankNow,"));
		}

		[Test]
		public void Gate19S9StartHasNoA6TestOnTheArmedPathOnly()
		{
			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("if (!firstRefineryCashPriority && !CashLedger.AdmitStage(s.Paygo, c.Stage, s.Bank, startCost,"),
				"S9 is skipped on the armed path; off = A6 as today");
			Assert.That(pipeline, Does.Contain("OutmatchCA.StageReserve(c.Stage,"), "S10 keeps its A6 test and its OUTMATCH extra");
		}

		[Test]
		public void Gate19KeepsTheS9NeedHoldAndItsUnitCapSpareWaiver()
		{
			Assert.That(Source(Defence), Does.Contain("&& !baseBuilder.UnitCapSpare())"), "the need hold is parity with today (addendum 09 section 3)");
			Assert.That(Source(Base), Does.Contain("public bool UnitCapSpare()"), "the waiver itself is unchanged in B6; its CapSpareCash learnable is a separate commit");
		}
	}
}
