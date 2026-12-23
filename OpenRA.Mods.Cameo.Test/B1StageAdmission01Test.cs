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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	// M8 B1 (B1 design 01 section 3, addendum 01): S2 (expansion refinery and the S2b wants) and S7 (refinery per field) starts carry no A6 test on the
	// armed path. The seam is one stage set (design section 2). The switch is default OFF in code and armed in ai.yaml with this commit (Fable review F2).
	[TestFixture]
	public sealed class B1StageAdmission01Test
	{
		const string Base = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";
		const string Pipeline = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs";
		const string Plan = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuildPlanCA.cs";
		const string Observer = "mods/CA/Traits/BotModules/IBotBuildingPickObserver.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The planner fake of S8CashHoldTest, with a record of who was asked the cash question and how often a claim was taken.
		sealed class CountingFeasibility : IBaseBuildFeasibility
		{
			public readonly List<BaseBuildStage> CashAsked = new();
			public int Claims;

			public bool StageAdmits(BaseBuildCandidate candidate) => true;

			public bool Feasible(BaseBuildCandidate candidate, out string admitted)
			{
				admitted = candidate.Name;
				return true;
			}

			public bool TryClaim(BaseBuildCandidate candidate, string admitted)
			{
				Claims++;
				return true;
			}

			public bool CashOnlyBlocked(BaseBuildCandidate candidate, int minBankPercent)
			{
				CashAsked.Add(candidate.Stage);
				return false;
			}
		}

		// A refinery at S2 only; the S8 hold on or off.
		static BaseBuildSnapshot S2Snapshot(bool s8Hold) => new()
		{
			WorldTick = 1000,
			Bank = 5000,
			TierLine = 3500,
			LowCashCut = true,
			SustainedActive = true,
			S8RejectedFallthrough = true,
			S8CashHold = s8Hold,
			S8HoldMaxTicks = 750,
			S8HoldMinBankPercent = 75,
			Owned = new Dictionary<string, int>(),
			InFlight = new Dictionary<string, int>(),
			BuildingCount = 10,
			StageSource = stage => stage == BaseBuildStage.S2ExpansionRefinery ? new[] { "refinery" } : null,
		};

		[Test]
		public void ArmedSetCarriesOnlyTheSwitchesThatAreOn()
		{
			Assert.That(CashLedger.PaygoFor(false, false, false, false), Is.EqualTo(CashLedger.PaygoStages.None), "both off = today");
			var b1 = CashLedger.PaygoFor(false, true, false, false);
			Assert.That(CashLedger.Has(b1, BaseBuildStage.S2ExpansionRefinery), Is.True);
			Assert.That(CashLedger.Has(b1, BaseBuildStage.S7RefineryPerField), Is.True);
			Assert.That(CashLedger.Has(b1, BaseBuildStage.S3Opening), Is.False, "B1 does not carry S3");
			Assert.That(CashLedger.Has(b1, BaseBuildStage.S9ExtraDefence), Is.False, "B1 does not carry the B6 bit");
			Assert.That(CashLedger.Has(CashLedger.PaygoFor(true, false, false, false), BaseBuildStage.S9ExtraDefence), Is.True, "B6 gives S9");
			Assert.That(CashLedger.Has(CashLedger.PaygoFor(true, true, false, false), BaseBuildStage.S9ExtraDefence), Is.True, "both switches keep S9");
			Assert.That(CashLedger.Has(CashLedger.PaygoFor(true, true, false, false), BaseBuildStage.S2ExpansionRefinery), Is.True, "both switches keep S2");
			Assert.That(CashLedger.Has(CashLedger.PaygoStages.None, BaseBuildStage.None), Is.False, "None is never armed");
		}

		[Test]
		public void AnArmedS2OrS7StartPassesAtZeroBankAndIgnoresTheReserve()
		{
			var armed = CashLedger.PaygoFor(false, true, false, false);
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S2ExpansionRefinery, 0, 1000, 0), Is.True, "S2 at zero bank");
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S7RefineryPerField, 0, 1000, 0), Is.True, "S7 at zero bank");
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S2ExpansionRefinery, 2000, 1000, 1500), Is.True, "S2: the reserve does not hold it");
		}

		[Test]
		public void SwitchOffOrAnUnarmedStageKeepsTheOldTest()
		{
			var off = CashLedger.PaygoFor(false, false, false, false);
			Assert.That(CashLedger.AdmitStage(off, BaseBuildStage.S2ExpansionRefinery, 0, 1000, 0), Is.False, "off: S2 refused at zero bank as today");
			Assert.That(CashLedger.AdmitStage(off, BaseBuildStage.S7RefineryPerField, 0, 1000, 0), Is.False, "off: S7 refused as today");
			Assert.That(CashLedger.AdmitStage(off, BaseBuildStage.S2ExpansionRefinery, 2000, 1000, 1500), Is.False, "off: the reserve holds S2");

			var b1 = CashLedger.PaygoFor(false, true, false, false);
			Assert.That(CashLedger.AdmitStage(b1, BaseBuildStage.S3Opening, 0, 1000, 0), Is.False, "B1 on, S3 unarmed: the A6 test refuses");
			Assert.That(CashLedger.AdmitStage(b1, BaseBuildStage.S8ProductionCycle, 900, 1000, 0), Is.False, "B1 on, S8 unarmed: the A6 test refuses");
		}

		[Test]
		public void TheB6ForwarderIsUnchangedAndDoesNotArmB1Stages()
		{
			Assert.That(CashLedger.AdmitStage(true, BaseBuildStage.S9ExtraDefence, 900, 1000, 0), Is.True, "B6 on: S9 has no A6 test");
			Assert.That(CashLedger.AdmitStage(false, BaseBuildStage.S9ExtraDefence, 900, 1000, 0), Is.False, "B6 off: S9 refused");
			Assert.That(CashLedger.AdmitStage(true, BaseBuildStage.S2ExpansionRefinery, 0, 1000, 0), Is.False, "the B6 flag alone does not arm S2");
			Assert.That(CashLedger.AdmitStage(true, BaseBuildStage.S10Fractions, 900, 1000, 0), Is.False, "S10 keeps its A6 test");
		}

		// Design pin 6: with B6 and B1 on and nothing else, every stage other than S2 and S7 is bit for bit as today (S9 is B6's own change, as before).
		[Test]
		public void WithB6AndB1OnEveryOtherStageIsAsToday()
		{
			var armed = CashLedger.PaygoFor(true, true, false, false);
			var others = new[]
			{
				BaseBuildStage.S1Power, BaseBuildStage.S3Opening, BaseBuildStage.S4AntiRush, BaseBuildStage.S5CoreOnce,
				BaseBuildStage.S6PassiveIncome, BaseBuildStage.S8ProductionCycle, BaseBuildStage.S9ExtraDefence, BaseBuildStage.S10Fractions,
			};
			int[] banks = { 0, 500, 900, 1000, 2000 };
			int[] costs = { 0, 1, 300, 1000 };
			int[] reserves = { 0, 500, 1500 };

			foreach (var stage in others)
				foreach (var bank in banks)
					foreach (var cost in costs)
						foreach (var reserve in reserves)
						{
							var expected = stage == BaseBuildStage.S9ExtraDefence || CashLedger.AdmitBuilding(bank, cost, reserve).Ok;
							Assert.That(CashLedger.AdmitStage(armed, stage, bank, cost, reserve), Is.EqualTo(expected),
								$"{stage} bank={bank} cost={cost} reserve={reserve}");
						}
		}

		[Test]
		public void SwitchIsDefaultOffAndTheSweepCarriesTheArmedSet()
		{
			var baseText = Source(Base);
			Assert.That(baseText, Does.Contain("public readonly bool StageAdmissionB1 = false;"), "code default OFF");
			Assert.That(baseText, Does.Contain("public bool StageAdmissionB1On => switchesActive && Info.StageAdmissionB1;"));
			Assert.That(baseText, Does.Contain("public CashLedger.PaygoStages PaygoArmed => CashLedger.PaygoFor(UnitAdmissionB6On, StageAdmissionB1On, StageAdmissionB7On, StageAdmissionB5On);"));
		}

		[Test]
		public void TheSnapshotAndTheCallSiteUseOneSeam()
		{
			Assert.That(Source(Plan), Does.Contain("public CashLedger.PaygoStages Paygo = CashLedger.PaygoStages.None;"));
			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("Paygo = baseBuilder.PaygoArmed,"));
			Assert.That(pipeline, Does.Contain("if (!firstRefineryCashPriority && !CashLedger.AdmitStage(s.Paygo, c.Stage, s.Bank, startCost, a6Reserve))"));
			Assert.That(pipeline, Does.Contain("var firstRefineryCashPriority = FirstRefineryCashPriority(queue, info, s.Bank, power);"), "only the emergency first refinery skips the cash test");
			Assert.That(pipeline, Does.Not.Contain("CashLedger.AdmitStage(baseBuilder.UnitAdmissionB6On"), "the B6 bool no longer reaches the call site");
		}

		// Design pin 4: the A5 substitute and the power checks come before the cash test, and the duplicate-demand guard comes after it.
		// The claim is taken once in the planner (pin 3 counts it).
		[Test]
		public void InPipelineFeasibleCoreThePowerChecksPrecedeTheArmedGateAndTheDuplicateGuardFollowsIt()
		{
			// Search only inside PipelineFeasibleCore, so an identical line elsewhere in the file cannot satisfy the order.
			var whole = Source(Pipeline);
			var core = whole.IndexOf("bool PipelineFeasibleCore(", StringComparison.Ordinal);
			Assert.That(core, Is.GreaterThan(0), "the method exists");
			var body = whole.Substring(core);
			var powerInfo = body.IndexOf("HardFloorPlantForLoad(queue, info)", StringComparison.Ordinal);
			var powerStart = body.IndexOf("PowerAllowsPick(queue, start,", StringComparison.Ordinal);
			var gate = body.IndexOf("if (!firstRefineryCashPriority && !CashLedger.AdmitStage(s.Paygo, c.Stage,", StringComparison.Ordinal);
			var duplicate = body.IndexOf("baseBuilder.DemandForQueuedItem(start.Name, queue.Actor) != null", StringComparison.Ordinal);

			Assert.That(powerInfo, Is.GreaterThan(0), "the load check (before the A5 swap)");
			Assert.That(powerStart, Is.GreaterThan(0), "the actual start check (after the A5 swap)");
			Assert.That(gate, Is.GreaterThan(0));
			Assert.That(duplicate, Is.GreaterThan(0));
			Assert.That(powerInfo, Is.LessThan(gate));
			Assert.That(powerStart, Is.LessThan(gate), "a failed power check still refuses before the cash test");
			Assert.That(gate, Is.LessThan(duplicate), "the duplicate-demand guard is kept after the cash test");
		}

		// Design pin 3: the same plan with the S8 hold on and off; a feasible S2 refinery is picked, the cash question is never asked for S2, the claim is taken once.
		[Test]
		public void AFeasibleS2RefineryIsPickedWithTheS8HoldOnAndOff()
		{
			foreach (var hold in new[] { true, false })
			{
				var f = new CountingFeasibility();
				var pick = BaseBuildPlanCA.Plan(S2Snapshot(hold), f, new MersenneTwister(1));

				Assert.That(pick.Stage, Is.EqualTo(BaseBuildStage.S2ExpansionRefinery), $"hold={hold}");
				Assert.That(pick.Candidate, Is.EqualTo("refinery"), $"hold={hold}");
				Assert.That(f.CashAsked, Is.Empty, "no cash question on this S2 plan (Fable N1: All() on an empty list is vacuously true, so assert emptiness)");
				Assert.That(f.Claims, Is.EqualTo(1), "the claim is taken once");
			}
		}

		// Design section 3 shadow: DEV only, rate-limited per name like pipeline_a6_hold, and written through the observer (the file row, C1).
		[Test]
		public void TheShadowRowIsDevOnlyRateLimitedAndWritesTheFileRow()
		{
			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid StageAdmitShadowRecord("),
				"compiled out of a release build");
			Assert.That(pipeline, Does.Contain("\"refinery_a6\" : \"s2b_a6\""));
			Assert.That(pipeline, Does.Contain("var shadowKey = c.Name + \"|\" + c.Stage + (wouldRefuse ? \"|old_refuse\" : \"|old_pass\");"),
				"rate limit per name and old A6 result (Fable N2), so a pass row cannot hide a refuse row");
			Assert.That(pipeline, Does.Contain("TechChainPaygo.HoldLogDue(stageShadowLogged.TryGetValue(shadowKey, out var last) ? last : -1, now)"),
				"rate limit checked before the row is built");
			Assert.That(pipeline, Does.Contain("o.BuildingB1Shadow(player, now, c.Name, c.Stage.ToString(), reason, wouldRefuse, bank, cost);"));
			Assert.That(Source(Observer), Does.Contain("void BuildingB1Shadow(Player owner, int tick, string actor, string stage, string reason, bool wouldRefuseToday, int bank, int cost) { }"),
				"a default method: other observers need no change");
		}
	}
}
