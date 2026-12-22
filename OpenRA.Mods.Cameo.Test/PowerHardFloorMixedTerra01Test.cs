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
	// Recovery-only pure arithmetic fixtures. Actual queue admission and the
	// order-to-queue window require separately authorised runtime coverage.
	[TestFixture]
	public sealed class PowerHardFloorMixedTerra01Test
	{
		[Test]
		public void StrictlyReducedShortfallAdmitsMixedProducerDuringRecovery()
		{
			// 1000/2000: target 2400, shortfall 1400.
			// +200/-100: target 2520, supply 1200, shortfall 1320.
			Assert.That(PowerArbiter.HardFloorImproves(1000, 2000, 200, 100, 1200, 200), Is.True);
			Assert.That(PowerArbiter.HardFloorImproves(1000, 2000, 121, 100, 1200, 200), Is.True,
				"one unit of improvement is sufficient");
		}

		[Test]
		public void EqualShortfallIsNotImprovement()
		{
			Assert.That(PowerArbiter.HardFloorImproves(1000, 2000, 120, 100, 1200, 200), Is.False);
		}

		[Test]
		public void IncreasedShortfallAndPureConsumerAreRejected()
		{
			Assert.That(PowerArbiter.HardFloorImproves(1000, 2000, 100, 100, 1200, 200), Is.False);
			Assert.That(PowerArbiter.HardFloorImproves(1000, 2000, 0, 100, 1200, 200), Is.False);
		}

		[Test]
		public void AlreadyMetFloorCannotUseRecoveryToCrossBelowIt()
		{
			// Before: 2400/2000 exactly meets 2400. After +100/-100:
			// 2500/2100 is below its new 2520 target, so recovery is not available.
			Assert.That(PowerArbiter.HardFloorImproves(2400, 2000, 100, 100, 1200, 200), Is.False);
		}
	}
}
