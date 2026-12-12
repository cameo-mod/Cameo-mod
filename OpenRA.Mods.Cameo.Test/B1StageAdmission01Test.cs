#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// M8 B1 (B1 design 01 section 3, addendum 01): S2 (expansion refinery and the S2b wants) and S7 (refinery per field) starts carry no A6 test on the
	// armed path. The seam is one stage set (design section 2). Code default OFF; this file pins the seam, the switch default and the call site.
	[TestFixture]
	public sealed class B1StageAdmission01Test
	{
		const string Base = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";
		const string Pipeline = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs";
		const string Plan = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuildPlanCA.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void ArmedSetCarriesOnlyTheSwitchesThatAreOn()
		{
			Assert.That(CashLedger.PaygoFor(false, false), Is.EqualTo(CashLedger.PaygoStages.None), "both off = today");
			var b1 = CashLedger.PaygoFor(false, true);
			Assert.That(CashLedger.Has(b1, BaseBuildStage.S2ExpansionRefinery), Is.True);
			Assert.That(CashLedger.Has(b1, BaseBuildStage.S7RefineryPerField), Is.True);
			Assert.That(CashLedger.Has(b1, BaseBuildStage.S3Opening), Is.False, "B1 does not carry S3");
			Assert.That(CashLedger.Has(b1, BaseBuildStage.S9ExtraDefence), Is.False, "B1 does not carry the B6 bit");
			Assert.That(CashLedger.Has(CashLedger.PaygoFor(true, false), BaseBuildStage.S9ExtraDefence), Is.True, "B6 gives S9");
			Assert.That(CashLedger.Has(CashLedger.PaygoFor(true, true), BaseBuildStage.S9ExtraDefence), Is.True, "both switches keep S9");
			Assert.That(CashLedger.Has(CashLedger.PaygoFor(true, true), BaseBuildStage.S2ExpansionRefinery), Is.True, "both switches keep S2");
			Assert.That(CashLedger.Has(CashLedger.PaygoStages.None, BaseBuildStage.None), Is.False, "None is never armed");
		}

		[Test]
		public void AnArmedS2OrS7StartPassesAtZeroBankAndIgnoresTheReserve()
		{
			var armed = CashLedger.PaygoFor(false, true);
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S2ExpansionRefinery, 0, 1000, 0), Is.True, "S2 at zero bank");
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S7RefineryPerField, 0, 1000, 0), Is.True, "S7 at zero bank");
			Assert.That(CashLedger.AdmitStage(armed, BaseBuildStage.S2ExpansionRefinery, 2000, 1000, 1500), Is.True, "S2: the reserve does not hold it");
		}

		[Test]
		public void SwitchOffOrAnUnarmedStageKeepsTheOldTest()
		{
			var off = CashLedger.PaygoFor(false, false);
			Assert.That(CashLedger.AdmitStage(off, BaseBuildStage.S2ExpansionRefinery, 0, 1000, 0), Is.False, "off: S2 refused at zero bank as today");
			Assert.That(CashLedger.AdmitStage(off, BaseBuildStage.S7RefineryPerField, 0, 1000, 0), Is.False, "off: S7 refused as today");
			Assert.That(CashLedger.AdmitStage(off, BaseBuildStage.S2ExpansionRefinery, 2000, 1000, 1500), Is.False, "off: the reserve holds S2");

			var b1 = CashLedger.PaygoFor(false, true);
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

		[Test]
		public void SwitchIsDefaultOffAndTheSweepCarriesTheArmedSet()
		{
			var baseText = Source(Base);
			Assert.That(baseText, Does.Contain("public readonly bool StageAdmissionB1 = false;"), "code default OFF");
			Assert.That(baseText, Does.Contain("public bool StageAdmissionB1On => switchesActive && Info.StageAdmissionB1;"));
			Assert.That(baseText, Does.Contain("public CashLedger.PaygoStages PaygoArmed => CashLedger.PaygoFor(UnitAdmissionB6On, StageAdmissionB1On);"));
		}

		[Test]
		public void TheSnapshotAndTheCallSiteUseOneSeam()
		{
			Assert.That(Source(Plan), Does.Contain("public CashLedger.PaygoStages Paygo = CashLedger.PaygoStages.None;"));
			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("Paygo = baseBuilder.PaygoArmed,"));
			Assert.That(pipeline, Does.Contain("if (!CashLedger.AdmitStage(s.Paygo, c.Stage, s.Bank, startCost, a6Reserve))"));
			Assert.That(pipeline, Does.Not.Contain("CashLedger.AdmitStage(baseBuilder.UnitAdmissionB6On"), "the B6 bool no longer reaches the call site");
		}

		[Test]
		public void TheShadowRowIsDevOnlyAndNamesItsReason()
		{
			var pipeline = Source(Pipeline);
			Assert.That(pipeline, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid StageAdmitShadowRecord("),
				"compiled out of a release build");
			Assert.That(pipeline, Does.Contain("\"refinery_a6\" : \"s2b_a6\""));
			Assert.That(pipeline, Does.Contain("would_refuse_today={4}"));
		}
	}
}
