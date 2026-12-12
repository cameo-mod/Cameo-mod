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
	// M8 B7 (B7 design 16ec5bdd section 4, addendum 01 N1): the S4 anti-rush start is not cut by the bank on the armed path. Site 1 (the candidate
	// filter) drops its bank term when StageAdmissionB7On; site 2 (the A6 line) passes through the S4 bit of the armed set. Default OFF in code.
	[TestFixture]
	public sealed class B7StageAdmission01Test
	{
		const string Base = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";
		const string Defence = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Defence.cs";
		const string Pipeline = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs";
		const string Ledger = "mods/CA/Traits/BotModules/BotModuleLogic/CashLedger.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheSwitchIsDefaultOffInCodeAndNotArmedInTheInfo()
		{
			var b = Source(Base);
			Assert.That(b, Does.Contain("public readonly bool StageAdmissionB7 = false;"));
			Assert.That(b, Does.Contain("public bool StageAdmissionB7On => switchesActive && Info.StageAdmissionB7;"));
		}

		[Test]
		public void TheArmedSetCarriesTheS4BitOnlyWhenTheSwitchIsOn()
		{
			var ledger = Source(Ledger);
			Assert.That(ledger, Does.Contain("public static PaygoStages PaygoFor(bool b6On, bool b1On, bool b7On = false) =>"));
			Assert.That(ledger, Does.Contain("| (b7On ? PaygoStages.S4AntiRush : PaygoStages.None);"));
			Assert.That(Source(Base), Does.Contain("CashLedger.PaygoFor(UnitAdmissionB6On, StageAdmissionB1On, StageAdmissionB7On)"));
		}

		[Test]
		public void SiteOneKeepsTheBankTermWhenOffAndDropsItWhenArmed()
		{
			var defence = Source(Defence);
			Assert.That(defence, Does.Contain("(!baseBuilder.StageAdmissionB7On && baseBuilder.ProductionCost(queue, info) > bank)"));
			Assert.That(defence, Does.Not.Contain("|| baseBuilder.ProductionCost(queue, info) > bank)"));
		}

		[Test]
		public void SiteTwoStillGoesThroughTheOneArmedSeam()
		{
			// The S4 start is admitted by the same seam as every other stage: the armed set, not a new test.
			Assert.That(Source(Pipeline), Does.Contain("CashLedger.AdmitStage(s.Paygo, c.Stage, s.Bank, startCost, a6Reserve)"));
		}
	}
}
