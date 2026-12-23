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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// M8 B5 (B5 design 01 section 5, addendum 01): S1, S3, S5, S6, S8 and S10 starts carry no A6 test on the armed path, the two waivers and the S8 cash hold
	// are never asked there, and the empty-sweep log and the ProdCap census read the same armed set. Switch default OFF in code; armed in ai.yaml in its own commit.
	[TestFixture]
	public sealed class B5StageAdmission01Test
	{
		const string Base = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";
		const string Pipeline = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs";
		const string ProdCap = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs";
		const string QueueBusy = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.QueueBusy01.cs";
		const string Observer = "mods/CA/Traits/BotModules/IBotBuildingPickObserver.cs";

		static readonly BaseBuildStage[] B5Stages =
		{
			BaseBuildStage.S1Power, BaseBuildStage.S3Opening, BaseBuildStage.S5CoreOnce,
			BaseBuildStage.S6PassiveIncome, BaseBuildStage.S8ProductionCycle, BaseBuildStage.S10Fractions,
		};

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The shipped ai.yaml (copied to source/packaging by the test csproj): the Player node, then the base builder's switch fields.
		static MiniYamlNode PlayerNode(string key) =>
			MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes.Single(n => n.Key == key);

		static string FieldOrNull(MiniYamlNode node, string key) => node.Value.Nodes.SingleOrDefault(n => n.Key == key)?.Value.Value?.Trim();

		// Design pin 1: each of the six stages, armed, starts at zero bank even with a reserve; off, the same start is refused as today.
		[Test]
		public void EachB5StageStartsAtZeroBankWhenArmedAndIsRefusedWhenOff()
		{
			var armed = CashLedger.PaygoFor(false, false, false, true);
			var off = CashLedger.PaygoFor(false, false, false, false);
			foreach (var stage in B5Stages)
			{
				Assert.That(CashLedger.AdmitStage(armed, stage, 0, 1000, 500), Is.True, $"{stage} armed at zero bank");
				Assert.That(CashLedger.AdmitStage(off, stage, 0, 1000, 0), Is.False, $"{stage} off at zero bank");
			}
		}

		// Design pin 2: an S3 and an S5 tech-chain start at zero bank with another tech-chain item in flight starts when armed. The waiver's two conditions
		// (bank above 0, nothing else in flight) are gone on the armed path, because the waiver is only asked after the A6 test fails.
		[Test]
		public void AnS3OrS5TechChainStartNeedsNoWaiverWhenArmed()
		{
			var armed = CashLedger.PaygoFor(false, false, false, true);
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S3Opening, 0, 1000, 0), Is.True, "S3 at zero bank, armed");
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S5CoreOnce, 0, 1000, 0), Is.True, "S5 at zero bank, armed");

			var pipeline = Source(Pipeline);
			var core = pipeline.IndexOf("bool PipelineFeasibleCore(", StringComparison.Ordinal);
			Assert.That(core, Is.GreaterThan(0), "the method exists");
			var body = pipeline.Substring(core);
			var gate = body.IndexOf("if (!firstRefineryCashPriority && !CashLedger.AdmitStage(s.Paygo, c.Stage,", StringComparison.Ordinal);
			var techWaiver = body.IndexOf("TechChainPaygo.Waives(c.Stage", StringComparison.Ordinal);
			var listedWaiver = body.IndexOf("BuildAllListed.Waives(c.Stage", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0));
			Assert.That(techWaiver, Is.GreaterThan(gate), "TechChainPaygo is asked only after the armed gate");
			Assert.That(listedWaiver, Is.GreaterThan(gate), "BuildAllListed is asked only after the armed gate");
		}

		// Design pin 3: an S8 start at 75 to 100 percent of its cost is not a hold when armed. The S8 hold (PipelineCashOnly) is taken only when the
		// A6 test fails, and the armed gate passes S8, so the hold cannot be taken and S8CashBlocked stays null.
		[Test]
		public void AnS8StartBetween75And100PercentIsNotHeldWhenArmed()
		{
			var armed = CashLedger.PaygoFor(false, false, false, true);
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S8ProductionCycle, 7500, 10000, 0), Is.True, "S8 at 75% of cost, armed");
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S8ProductionCycle, 9999, 10000, 5000), Is.True, "S8 near full cost with a tier reserve, armed");
			Assert.That(CashLedger.AdmitStage(CashLedger.PaygoFor(false, false, false, false), BaseBuildStage.S8ProductionCycle, 7500, 10000, 0), Is.False,
				"S8 off: the A6 test refuses, and the hold is the cash-only case");

			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("if (PipelineFeasibleCore(queue, buildableNames, power, s, c, out _, out var cashCost))"),
				"PipelineCashOnly returns false (no hold) whenever the core passes, which the armed gate makes true for S8");
			Assert.That(Source(Base), Does.Contain("public readonly int S8HoldMinBankPercent = 75;"), "the hold's own knob is unchanged (M7 deletes it with the hold)");
		}

		// Design pin 4: an S10 start with the OUTMATCH extra above zero is refused off and starts armed (the extra is an argument of the skipped test).
		[Test]
		public void AnS10StartWithTheOutmatchExtraStartsWhenArmed()
		{
			const int price = 1000, reserve = 500, outmatchExtra = 300;
			var armed = CashLedger.PaygoFor(false, false, false, true);
			var off = CashLedger.PaygoFor(false, false, false, false);
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S10Fractions, 0, price, reserve + outmatchExtra), Is.True, "S10 with the extra, armed");
			Assert.That(CashLedger.AdmitStage(off, BaseBuildStage.S10Fractions, price + reserve, price, reserve + outmatchExtra), Is.False,
				"S10 off: the extra holds it below price + reserve + extra");
		}

		// Design pin 5: with B6, B1 and B7 on and B5 off, the six B5 stages are bit for bit as today (the mirror of B6's and B1's pins). B7 has no bit yet.
		[Test]
		public void WithB6B1AndB7OnTheB5StagesAreAsToday()
		{
			var armed = CashLedger.PaygoFor(true, true, true, false);
			int[] banks = { 0, 500, 900, 1000, 2000 };
			int[] costs = { 0, 1, 300, 1000 };
			int[] reserves = { 0, 500, 1500 };
			foreach (var stage in B5Stages)
				foreach (var bank in banks)
					foreach (var cost in costs)
						foreach (var reserve in reserves)
							Assert.That(CashLedger.AdmitStage(armed, stage, bank, cost, reserve), Is.EqualTo(CashLedger.AdmitBuilding(bank, cost, reserve).Ok),
								$"{stage} bank={bank} cost={cost} reserve={reserve}");
		}

		// Design pin 6: with all armed switches on, no AdmitBuilding call decides a start in the feasibility core. The armed set is every B5 stage and every
		// B1, B6 and B7 stage (S4 is B7's bit and is armed with the others).
		[Test]
		public void WithTheArmedSwitchesOnNoAdmitBuildingDecidesAStartInTheCore()
		{
			var pipeline = Source(Pipeline);
			var core = pipeline.IndexOf("bool PipelineFeasibleCore(", StringComparison.Ordinal);
			var end = pipeline.IndexOf("int TechChainInFlight()", core, StringComparison.Ordinal);
			Assert.That(core, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(core));
			var body = pipeline.Substring(core, end - core);
			Assert.That(body, Does.Not.Contain("CashLedger.AdmitBuilding("), "the only cash test in the core is the armed seam");
			Assert.That(body, Does.Contain("CashLedger.AdmitStage(s.Paygo, c.Stage,"));

			var all = CashLedger.PaygoFor(true, true, true, true);
			foreach (var stage in B5Stages)
				Assert.That(CashLedger.AdmitStage(all, stage, 0, 1000, 500), Is.True, $"{stage} starts with every switch on");
			for (var i = 1; i <= 10; i++)
				Assert.That(CashLedger.Has(all, (BaseBuildStage)i), Is.True, $"stage {i} is armed with every switch on (B6, B1, B7, B5); S4 is B7's bit and is armed by B7");
		}

		[Test]
		public void TheSwitchIsDefaultOffAndReadThroughTheArmedSet()
		{
			var baseText = Source(Base);
			Assert.That(baseText, Does.Contain("public readonly bool StageAdmissionB5 = false;"), "code default OFF");
			Assert.That(baseText, Does.Contain("public bool StageAdmissionB5On => switchesActive && Info.StageAdmissionB5;"));
			Assert.That(baseText, Does.Contain("CashLedger.PaygoFor(UnitAdmissionB6On, StageAdmissionB1On, StageAdmissionB7On, StageAdmissionB5On);"));
		}

		// Design section 5.4 (V1): the feasible-idle census reads the armed set. The budget is unbounded when armed (any buildable unit is feasible); the veto stays.
		[Test]
		public void TheProdCapCensusHasNoCashTermWhenArmed()
		{
			Assert.That(Source(ProdCap), Does.Contain("var budget = baseBuilder.UnitAdmissionB6On && baseBuilder.StageAdmissionB5On ? long.MaxValue : bank - Math.Max(0, reserve);"));
			// F3: the capacity trigger's bank term keeps no S8 reserve when S8 is armed (the census keeps the reserve).
			Assert.That(Source(ProdCap), Does.Contain("var shortReserve = CashLedger.Has(snapshot.Paygo, BaseBuildStage.S8ProductionCycle) ? 0 : reserve;"));
			Assert.That(Source(ProdCap), Does.Contain("var vetoed = ProdCapCA.Vetoed(since, now, ProdCapCA.IdleVetoTicks);"), "the idle veto is unchanged");
		}

		// Design section 5.4: the empty-sweep log never reports 'cash' for a stage whose armed test passes.
		[Test]
		public void TheEmptySweepLogReadsTheArmedSet()
		{
			Assert.That(Source(QueueBusy), Does.Contain("CashLedger.AdmitStage(snapshot.Paygo, OwnedOrQueued(info) ? BaseBuildStage.S10Fractions : QueueBusyCA.RescueStage(QueueBusy02On, true),"));
			// F2: the QueueBusy need input takes reserve 0 when S10 is armed (the need line of the QueueBusy owner).
			Assert.That(Source(QueueBusy), Does.Contain("CashLedger.Has(snapshot.Paygo, BaseBuildStage.S10Fractions) ? 0 : CashLedger.BuildingReserve(BaseBuildStage.S10Fractions"));
		}

		// Design pin 5 shadow and section 6: DEV rows for the six stages (reason b5_a6), written through the observer.
		[Test]
		public void TheB5ShadowRowIsWrittenThroughTheObserver()
		{
			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("o.BuildingB5Shadow(player, now, c.Name, c.Stage.ToString(), \"b5_a6\", wouldRefuse, OldWaived(queue, start, c, s), bank, cost);"));
			Assert.That(pipeline, Does.Contain("var b5Stage = c.Stage == BaseBuildStage.S1Power"));
			Assert.That(Source(Observer), Does.Contain("void BuildingB5Shadow(Player owner, int tick, string actor, string stage, string reason, bool wouldRefuseToday, bool oldWaived, int bank, int cost) { }"),
				"a default method: other observers need no change");
		}

		// Fable N3: the DEV file carries both shadow rows, and the arm is on the generic base builder only (classic absent).
		[Test]
		public void TheShadowRowsAreInTheDevFileAndTheArmIsGenericOnly()
		{
			var dev = Source("mods/Cameo.Dev/AiPlayerTelemetryDev.Coverage.cs");
			Assert.That(dev, Does.Contain("\"bb_b1_shadow\""));
			Assert.That(dev, Does.Contain("\"bb_b5_shadow\""));
			Assert.That(FieldOrNull(PlayerNode("BaseBuilderBotModuleCA@generic"), "StageAdmissionB5"), Is.EqualTo("true"));
			Assert.That(FieldOrNull(PlayerNode("BaseBuilderBotModuleCA@classic"), "StageAdmissionB5"), Is.Null);
		}

		// Fable N2: the DEV limiter is keyed on the name and the old A6 result, so a pass row never hides a refuse row for the same name.
		[Test]
		public void TheShadowLimiterIsKeyedOnNameAndResult()
		{
			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("var shadowKey = c.Name + \"|\" + c.Stage + (wouldRefuse ? \"|old_refuse\" : \"|old_pass\");"));
			Assert.That(pipeline, Does.Contain("stageShadowLogged[shadowKey] = now;"));
		}
	}
}
