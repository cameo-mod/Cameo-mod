#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PowerHardFloorCrossingSol01Test
	{
		[Test]
		public void MixedRecoveryMayCrossUpwardToItsNewTarget()
		{
			// Start at 2370/2000, below 2400. The mixed plant reaches 2520/2100.
			Assert.That(PowerArbiter.HardFloorImproves(2370, 2000, 150, 100, 1200, 200), Is.True);
			Assert.That(PowerArbiter.HardFloorAdmits(2370, 2000, 150, 100, 1200, 200), Is.True);
		}
	}
}
