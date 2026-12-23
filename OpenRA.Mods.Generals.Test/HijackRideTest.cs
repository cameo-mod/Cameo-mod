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
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Retail HijackerUpdate: rides until the vehicle is destroyed, then steps out, or parachutes from the air.</summary>
	[TestFixture]
	public sealed class HijackRideTest
	{
		[TestCase(false, 0, RideEnd.Riding)]
		[TestCase(false, 4000, RideEnd.Riding)]
		[TestCase(true, 0, RideEnd.StepOut)]
		[TestCase(true, 4000, RideEnd.Parachute)]
		public void EndsWithTheVehicle(bool gone, int height, RideEnd expected)
		{
			Assert.That(HijackRideRules.Next(gone, height), Is.EqualTo(expected));
		}
	}
}
