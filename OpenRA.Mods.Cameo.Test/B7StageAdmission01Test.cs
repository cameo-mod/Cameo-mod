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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	// M8 B7 (B7 design 16ec5bdd section 4, addendum 01 N1): the S4 anti-rush start is not cut by the bank on the armed path. Site 1 (the candidate
	// filter) drops its bank term when StageAdmissionB7On; site 2 (the A6 line) passes through the S4 bit of the armed set. The C# default is OFF; the
	// arming is the ai.yaml line on BaseBuilderBotModuleCA@generic (catalogue row B7_stage_admission; Fable review R_M8_B7_3CB8B049_FABLE_01 F1-F4).
	[TestFixture]
	public sealed class B7StageAdmission01Test
	{
		const string Base = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";
		const string Defence = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Defence.cs";
		const string Pipeline = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs";
		const string Ledger = "mods/CA/Traits/BotModules/BotModuleLogic/CashLedger.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The planner fake: every candidate passes the stage cap, A1-A6 and the claim.
		sealed class AdmitAllFeasibility : IBaseBuildFeasibility
		{
			public bool StageAdmits(BaseBuildCandidate candidate) => true;

			public bool Feasible(BaseBuildCandidate candidate, out string admitted)
			{
				admitted = candidate.Name;
				return true;
			}

			public bool TryClaim(BaseBuildCandidate candidate, string admitted) => true;

			public bool CashOnlyBlocked(BaseBuildCandidate candidate, int minBankPercent) => false;
		}

		// One anti-rush defence at S4 and nothing else, at zero bank (the tier test is open for S4 at any bank).
		static BaseBuildSnapshot S4Snapshot() => new()
		{
			WorldTick = 1000,
			Bank = 0,
			TierLine = 3500,
			LowCashCut = true,
			SustainedActive = true,
			S8RejectedFallthrough = true,
			Owned = new Dictionary<string, int>(),
			InFlight = new Dictionary<string, int>(),
			BuildingCount = 10,
			StageSource = stage => stage == BaseBuildStage.S4AntiRush ? new[] { "gun" } : null,
		};

		[Test]
		public void TheSwitchIsDefaultOffInCode()
		{
			var b = Source(Base);
			Assert.That(b, Does.Contain("public readonly bool StageAdmissionB7 = false;"));
			Assert.That(b, Does.Contain("public bool StageAdmissionB7On => switchesActive && Info.StageAdmissionB7;"));
		}

		[Test]
		public void TheArmedSetCarriesTheS4BitOnlyWhenTheSwitchIsOn()
		{
			var ledger = Source(Ledger);
			Assert.That(ledger, Does.Contain("public static PaygoStages PaygoFor(bool b6On, bool b1On, bool b7On, bool b5On) =>"));
			Assert.That(ledger, Does.Contain("| (b7On ? PaygoStages.S4AntiRush : PaygoStages.None);"));
			Assert.That(Source(Base), Does.Contain("CashLedger.PaygoFor(UnitAdmissionB6On, StageAdmissionB1On, StageAdmissionB7On, false)"));
		}

		[Test]
		public void SiteOneKeepsTheBankTermWhenOffAndDropsItWhenArmed()
		{
			var defence = Source(Defence);
			Assert.That(defence, Does.Contain("if (!IsGroundDefence(info) || NoSpaceBanned(info.Name))"));
			Assert.That(defence, Does.Contain("if (baseBuilder.ProductionCost(queue, info) > bank)"));
			Assert.That(defence, Does.Contain("if (!baseBuilder.StageAdmissionB7On)"));
			Assert.That(defence, Does.Not.Contain("|| baseBuilder.ProductionCost(queue, info) > bank)"));
		}

		[Test]
		public void SiteTwoStillGoesThroughTheOneArmedSeam()
		{
			// The S4 start is admitted by the same seam as every other stage: the armed set, not a new test.
			Assert.That(Source(Pipeline), Does.Contain("CashLedger.AdmitStage(s.Paygo, c.Stage, s.Bank, startCost, a6Reserve)"));
		}

		// F3: the two S4 shadow rows are DEV only, rate limited per name, and written through the B1 observer row with their own reasons.
		[Test]
		public void TheS4ShadowRowsAreDevOnlyRateLimitedAndWriteTheB1ObserverRow()
		{
			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("c.Stage != BaseBuildStage.S7RefineryPerField && c.Stage != BaseBuildStage.S4AntiRush))"),
				"s4_a6 is recorded for an S4 start the armed set lets through");
			Assert.That(pipeline, Does.Contain("var reason = c.Stage == BaseBuildStage.S4AntiRush ? \"s4_a6\" : baseBuilder.Info.RefineryTypes.Contains(c.Name) ? \"refinery_a6\" : \"s2b_a6\";"));

			var defence = Source(Defence);
			Assert.That(defence, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid S4FilterShadowRecord(ActorInfo info, int bank, int cost)"),
				"s4_filter is compiled out of a release build");
			Assert.That(defence, Does.Contain("S4FilterShadowRecord(info, bank, baseBuilder.ProductionCost(queue, info));"), "s4_filter is called at site 1, only for a defence the bank term cuts");
			Assert.That(defence, Does.Contain("TechChainPaygo.HoldLogDue(s4FilterLogged.TryGetValue(info.Name, out var last) ? last : -1, now)"),
				"s4_filter is rate limited per name");
			Assert.That(defence, Does.Contain("o.BuildingB1Shadow(player, now, info.Name, BaseBuildStage.S4AntiRush.ToString(), \"s4_filter\", true, bank, cost);"));
		}

		// F4 (1): the seam. An armed S4 start passes at zero bank with no reserve; off, the old test refuses it.
		[Test]
		public void AnArmedS4StartPassesAtZeroBankAndOffKeepsTheOldTest()
		{
			var armed = CashLedger.PaygoFor(false, false, true, false);
			var off = CashLedger.PaygoFor(false, false, false, false);
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S4AntiRush, 0, 1000, 0), Is.True, "B7 on: S4 at zero bank");
			Assert.That(CashLedger.AdmitStage(off, BaseBuildStage.S4AntiRush, 0, 1000, 0), Is.False, "off: S4 refused at zero bank as today");
		}

		// F4 (2): B7 alone changes S4 and no other stage; every other stage keeps the A6 test as today.
		[Test]
		public void B7AloneChangesS4AndNoOtherStage()
		{
			var armed = CashLedger.PaygoFor(false, false, true, false);
			int[] banks = { 0, 500, 900, 1000, 2000 };
			int[] costs = { 0, 1, 300, 1000 };
			int[] reserves = { 0, 500, 1500 };

			foreach (var stage in BaseBuildPlanCA.Stages)
				foreach (var bank in banks)
					foreach (var cost in costs)
						foreach (var reserve in reserves)
						{
							var today = CashLedger.AdmitBuilding(bank, cost, reserve).Ok;
							var expected = stage == BaseBuildStage.S4AntiRush || today;
							Assert.That(CashLedger.AdmitStage(armed, stage, bank, cost, reserve), Is.EqualTo(expected),
								$"{stage} bank={bank} cost={cost} reserve={reserve}");
						}

			Assert.That(CashLedger.AdmitBuilding(0, 1000, 0).Ok, Is.False, "the A6 test refuses S4 at zero bank, so the armed S4 pass is a change");
		}

		// F4 (3): the walk at zero bank. The tiers stay open for S4 at any bank (BaseBuildTiersCA.Open), so a feasible S4 defence is the pick.
		[Test]
		public void AFeasibleS4DefenceIsPickedAtZeroBank()
		{
			var pick = BaseBuildPlanCA.Plan(S4Snapshot(), new AdmitAllFeasibility(), new MersenneTwister(1));

			Assert.That(pick.Stage, Is.EqualTo(BaseBuildStage.S4AntiRush));
			Assert.That(pick.Candidate, Is.EqualTo("gun"));
		}

		// F4 (4): no cancel path. A cut is a pick filter, never a cancel of an order already placed.
		[Test]
		public void TheDefenceSiteHasNoCancelPath()
		{
			Assert.That(Source(Defence), Does.Not.Contain("Cancel"));
		}
	}
}
