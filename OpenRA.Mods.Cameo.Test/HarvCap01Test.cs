#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits;
using Cap = OpenRA.Mods.CA.Traits.HarvesterRefineryCap;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-CAP-01 (USER ruling HARV-VALUE; RCA ARMY_SIZE_RCA_01): in the 1v1 playtest of 2026-12-06 the bot held 7 to 9 harvesters on two refineries,
	// because the fixed value limit (12,000) was the value for three. The cap now follows the refineries that stand.
	[TestFixture]
	public sealed class HarvCap01Test
	{
		const int Harvester = 1670;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheCapIsTheValuePerRefineryTimesTheStandingRefineries()
		{
			Assert.That(Cap.Cap(4000, 0), Is.EqualTo(0));
			Assert.That(Cap.Cap(4000, 2), Is.EqualTo(8000));
			Assert.That(Cap.Cap(4000, 3), Is.EqualTo(12000));
			Assert.That(Cap.Cap(-5, 3), Is.EqualTo(0));
			Assert.That(Cap.Cap(int.MaxValue, 3), Is.EqualTo(int.MaxValue));
		}

		[Test]
		public void TwoRefineriesHoldAtFourHarvestersNotSeven()
		{
			var cap = Cap.Cap(4000, 2);
			Assert.That(Cap.Verdict(3, 0, cap, 3 * Harvester, 0, Harvester), Is.EqualTo(Cap.ReasonUnder), "the 4th: 6,680 of 8,000");
			Assert.That(Cap.Verdict(4, 0, cap, 4 * Harvester, 0, Harvester), Is.EqualTo(Cap.ReasonHold), "the 5th would be 8,350");
			Assert.That(Cap.Admits(Cap.ReasonHold), Is.False);
			Assert.That(Cap.Admits(Cap.ReasonUnder), Is.True);
		}

		[Test]
		public void AQueuedHarvesterCountsAtItsCost()
		{
			var cap = Cap.Cap(4000, 2);
			Assert.That(Cap.Verdict(3, 1, cap, 3 * Harvester, Harvester, Harvester), Is.EqualTo(Cap.ReasonHold));
		}

		[Test]
		public void TheValueExactlyAtTheCapIsAdmitted()
		{
			Assert.That(Cap.Verdict(1, 0, 4000, 2000, 0, 2000), Is.EqualTo(Cap.ReasonUnder));
			Assert.That(Cap.Verdict(1, 0, 4000, 2000, 0, 2001), Is.EqualTo(Cap.ReasonHold));
		}

		[Test]
		public void TheFirstHarvesterIsAlwaysAdmitted()
		{
			Assert.That(Cap.Verdict(0, 0, 0, 0, 0, Harvester), Is.EqualTo(Cap.ReasonFirst), "no refinery stands, no harvester lives");
			Assert.That(Cap.Verdict(0, 1, 0, 0, Harvester, Harvester), Is.EqualTo(Cap.ReasonHold), "one is already queued");
		}

		[Test]
		public void TheSwitchIsOffInCodeAndTheRowIsRegistered()
		{
			var info = new HarvesterBotModuleCAInfo();
			Assert.That(info.HarvesterRefineryValueCap, Is.False);
			Assert.That(info.HarvesterValuePerRefinery, Is.EqualTo(4000));
			Assert.That(AblationIds.HarvRefineryCap, Is.EqualTo("harv_refinery_value_cap"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.HarvRefineryCap));
		}

		[Test]
		public void TheModuleGatesOnTheSwitchAndTheRowAndReadsTheLearnedKnob()
		{
			var src = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(src, Does.Contain("bool HarvRefineryCapOn => Info.HarvesterRefineryValueCap && !ablateHarvRefineryCap.Off(player, AblationIds.HarvRefineryCap);"));
			Assert.That(src, Does.Contain("RefineryLearn.Resolve(harvCapKnobs, HarvesterRefineryCap.Knob, Info.HarvesterValuePerRefinery,"));
			Assert.That(src, Does.Contain("refineries.Actors.Count(a => !a.IsDead && a.IsInWorld)"), "standing refineries, not planned ones");
			Assert.That(src, Does.Contain("foreach (var a in world.ActorsHavingTrait<Harvester>())"), "every Harvester-trait actor counts");
			Assert.That(src, Does.Contain("RecordHarvesterChange(\"harvester_cap_hold\", verdict, numHarvesters, limit);"));
		}
	}
}
