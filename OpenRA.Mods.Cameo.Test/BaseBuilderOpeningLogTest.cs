#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// W2 (Leader GO, log-only): the opening barracks policy names its branch and its power, cash and buildable flags in the
	// decision log. These tests pin the reason mapping and prove the policy's decision code is unchanged: the power-sufficiency
	// check (which records to the power observers) is still called exactly once, and every log call is armed by OpeningLogOn.
	[TestFixture]
	public class BaseBuilderOpeningLogTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(System.AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void PowerStepNamesThePickOrTheReasonItWasNotMade()
		{
			Assert.That(BaseBuilderOpeningLogCA.PowerStepReason(true, true, true), Is.EqualTo("power_queued"));
			Assert.That(BaseBuilderOpeningLogCA.PowerStepReason(false, false, false), Is.EqualTo("power_unbuildable"));
			Assert.That(BaseBuilderOpeningLogCA.PowerStepReason(false, true, false), Is.EqualTo("power_cash"));
			Assert.That(BaseBuilderOpeningLogCA.PowerStepReason(false, true, true), Is.EqualTo("power_pick"));
		}

		[Test]
		public void BarracksStepNamesEachBranchOfTheOpeningPolicy()
		{
			// The barracks is not buildable: the first reason, whatever the rest says.
			Assert.That(BaseBuilderOpeningLogCA.BarracksStepReason(false, false, false, false, true, true), Is.EqualTo("barracks_unbuildable"));
			// Buildable but not affordable.
			Assert.That(BaseBuilderOpeningLogCA.BarracksStepReason(true, false, false, false, true, true), Is.EqualTo("barracks_cash"));
			// Affordable and the power check passes: the barracks pick.
			Assert.That(BaseBuilderOpeningLogCA.BarracksStepReason(true, true, true, true, true, true), Is.EqualTo("barracks_pick"));
			// Power check fails and no power plant can be picked.
			Assert.That(BaseBuilderOpeningLogCA.BarracksStepReason(true, true, true, false, false, false), Is.EqualTo("barracks_low_power_no_power"));
			// Power check fails and the power plant is not affordable.
			Assert.That(BaseBuilderOpeningLogCA.BarracksStepReason(true, true, true, false, true, false), Is.EqualTo("barracks_low_power_cash"));
			// Power check fails and the power plant is affordable: the low-power pick.
			Assert.That(BaseBuilderOpeningLogCA.BarracksStepReason(true, true, true, false, true, true), Is.EqualTo("low_power_pick"));
		}

		[Test]
		public void PowerCheckFlagReportsWhetherTheCheckRan()
		{
			Assert.That(BaseBuilderOpeningLogCA.PowerCheckFlag(false, false), Is.EqualTo("not_checked"));
			Assert.That(BaseBuilderOpeningLogCA.PowerCheckFlag(true, true), Is.EqualTo("ok"));
			Assert.That(BaseBuilderOpeningLogCA.PowerCheckFlag(true, false), Is.EqualTo("low"));
		}

		[Test]
		public void PowerCheckIsStillCalledOnceAndEveryLogCallIsArmed()
		{
			var text = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");

			// The one call to the power-sufficiency check is kept as it was (it records to the power observers).
			Assert.That(Regex.Matches(text, @"HasSufficientPowerForActor\(barracks\)").Count, Is.EqualTo(1));

			// Every NoteOpening call sits behind OpeningLogOn: the release build does no extra work.
			foreach (Match m in Regex.Matches(text, @"NoteOpening\("))
			{
				var window = text.Substring(System.Math.Max(0, m.Index - 400), System.Math.Min(400, m.Index));
				Assert.That(window, Does.Contain("OpeningLogOn"), "NoteOpening call not guarded at offset " + m.Index);
			}
		}
	}
}
