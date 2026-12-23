#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// Static successor fixtures for the scoped power-floor patch. The ordinary
	// order-to-queue window remains unproven until an engine receipt exists.
	[TestFixture]
	public sealed class PowerHardFloorTerra01Test
	{
		[Test]
		public void LegacyTargetRetainsOffAndAblatedSubFloorValues()
		{
			Assert.That(PowerArbiter.TargetSupply(1000, 1000, 0), Is.EqualTo(1000));
			Assert.That(PowerArbiter.TargetSupply(300, 0, -50), Is.EqualTo(300));
			var legacy = PowerArbiter.Assess(1200, 1000, 1000, 0, 1200, 1000);
			Assert.That(legacy.TargetSupply, Is.EqualTo(1000));
			Assert.That(legacy.AdmitsPlant(100), Is.False, "the off-path crawl candidate is rejected as on the base");
		}

		[Test]
		public void ArmedHardFloorUsesEffectiveValuesAndKeepsLargerLearnedValues()
		{
			Assert.That(PowerArbiter.HardFloorTarget(1000, 1000, 0), Is.EqualTo(1200));
			Assert.That(PowerArbiter.HardFloorTarget(300, 1200, 200), Is.EqualTo(500));
			Assert.That(PowerArbiter.HardFloorTarget(4001, 1000, 0), Is.EqualTo(4802));
			Assert.That(PowerArbiter.HardFloorTarget(1000, 1500, 900), Is.EqualTo(1900));
			Assert.That(PowerArbiter.HardFloorTarget(0, 0, 0), Is.EqualTo(200));
		}

		[Test]
		public void GrossPositiveAndNegativePowerAreNotCollapsedToNet()
		{
			Assert.That(PowerArbiter.HardFloorAdmits(2400, 2000, 100, 100, 1200, 200), Is.False,
				"2500 supply is below ceil(1.20 x 2100) = 2520 despite zero net change");
			Assert.That(PowerArbiter.HardFloorAdmits(2420, 2000, 100, 100, 1200, 200), Is.True,
				"2520 exactly meets the new target");
		}

		[Test]
		public void SequentialCandidatesUseDemandAlreadyReservedByTheFirst()
		{
			Assert.That(PowerArbiter.HardFloorAdmits(2470, 2000, 0, 40, 1200, 200), Is.True);
			Assert.That(PowerArbiter.HardFloorAdmits(2470, 2040, 0, 50, 1200, 200), Is.False,
				"the second comparison includes the first start's 40 demand");
		}
	}
}
