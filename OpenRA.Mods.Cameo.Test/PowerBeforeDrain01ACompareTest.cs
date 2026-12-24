#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PowerBeforeDrain01ACompareTest
	{
		[Test]
		public void PositivePowerRefineryIsNotAPlantOffer()
		{
			var power = new PowerInfo();
			typeof(PowerInfo).GetField(nameof(PowerInfo.Amount)).SetValue(power, 100);
			var refinery = new ActorInfo("refinery", new BuildingInfo(), new RefineryInfo(), power);
			var ordinary = new ActorInfo("plant", new BuildingInfo(), power);
			power.RulesetLoaded(null, refinery);
			Assert.That(PowerArbiter.PowerChange(refinery).Supply, Is.GreaterThan(0));
			Assert.That(PowerBeforeDrain01ACompare.IsRefinery(refinery, false), Is.True);
			Assert.That(PowerBeforeDrain01ACompare.IsRefinery(ordinary, true), Is.True);
			Assert.That(PowerBeforeDrain01ACompare.IsRefinery(ordinary, false), Is.False);
			// Even when this refinery would win on power per price, the caller
			// keeps the ordinary plant as the candidate.
			var chosen = PowerBeforeDrain01ACompare.IsRefinery(refinery, false) ? ordinary : refinery;
			Assert.That(chosen.Name, Is.EqualTo("plant"));
		}

		[Test]
		public void BannedOrNavalPlantDoesNotDisplaceTheOldPick()
		{
			Assert.That(PowerBeforeDrain01ACompare.Eligible(false, false, true), Is.False, "banned best");
			Assert.That(PowerBeforeDrain01ACompare.Eligible(false, true, true), Is.True, "legal second");
			Assert.That(PowerBeforeDrain01ACompare.Eligible(false, true, false), Is.False, "target refusal");
			Assert.That(PowerBeforeDrain01ACompare.Eligible(true, true, true), Is.False, "naval only: no new pick");
		}

		[Test]
		public void AClosingPlantBeatsABetterRatioAndCheapestCloserWins()
		{
			Assert.That(PowerBeforeDrain01ACompare.Better(true, 600, 80, 100, "small", false, 400, 40, 100, "ratio"), Is.True);
			Assert.That(PowerBeforeDrain01ACompare.Better(true, 600, 80, 100, "small", true, 1000, 40, 300, "large"), Is.True);
		}

		[Test]
		public void WithNoCloserPreferRatioThenCheaperFasterName()
		{
			Assert.That(PowerBeforeDrain01ACompare.Better(false, 600, 80, 120, "a", false, 1000, 40, 100, "b"), Is.True);
			Assert.That(PowerBeforeDrain01ACompare.Better(false, 600, 80, 120, "a", false, 1000, 40, 200, "b"), Is.True);
			Assert.That(PowerBeforeDrain01ACompare.Better(false, 600, 40, 120, "b", false, 600, 80, 120, "a"), Is.True);
			Assert.That(PowerBeforeDrain01ACompare.Better(false, 600, 40, 120, "a", false, 600, 40, 120, "b"), Is.True);
		}
	}
}
