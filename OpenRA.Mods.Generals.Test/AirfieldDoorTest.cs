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
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>A hangar door follows its parking place (retail ParkingPlaceBehavior holds the door open from reserveSpace to releaseSpace; ProductionUpdate door times
	/// 2000, 3000 and 2000 ms, 60, 90 and 60 ticks).</summary>
	[TestFixture]
	public sealed class AirfieldDoorTest
	{
		const int Open = 60, Wait = 90, Close = 60;

		static int Run(AirfieldDoor d, bool inUse, int ticks)
		{
			for (var i = 0; i < ticks; i++)
				d.Tick(inUse, Open, Wait, Close);

			return d.Openness;
		}

		[Test]
		public void StartsShutAndOpensInTheOpenTime()
		{
			var d = new AirfieldDoor();
			Assert.That(d.Openness, Is.Zero);
			Assert.That(Run(d, true, Open - 5), Is.LessThan(1024), "not open before the open time is nearly up");
			Assert.That(Run(d, true, 5), Is.EqualTo(1024), "fully open within the open time");
		}

		[Test]
		public void StaysOpenWhileInUse()
		{
			var d = new AirfieldDoor();
			Run(d, true, Open);
			Assert.That(Run(d, true, 1000), Is.EqualTo(1024));
		}

		[Test]
		public void HoldsOpenForTheWaitThenClosesInTheCloseTime()
		{
			var d = new AirfieldDoor();
			Run(d, true, Open);
			Assert.That(Run(d, false, Wait), Is.EqualTo(1024), "still open for the wait after the place falls out of use");
			Assert.That(Run(d, false, Close - 5), Is.GreaterThan(0), "still closing shortly before the close time");
			Assert.That(Run(d, false, 5), Is.Zero, "shut within the close time");
			Assert.That(Run(d, false, 100), Is.Zero);
		}

		[Test]
		public void ReusedWhileClosingOpensAgainFromWhereItIs()
		{
			var d = new AirfieldDoor();
			Run(d, true, Open);
			Run(d, false, Wait + Close / 2);
			var half = d.Openness;
			Assert.That(half, Is.InRange(1, 1023));
			Assert.That(Run(d, true, 1), Is.GreaterThan(half));
			Assert.That(Run(d, true, Open), Is.EqualTo(1024));
		}

		[Test]
		public void OpennessNeverLeavesItsRange()
		{
			var d = new AirfieldDoor();
			for (var i = 0; i < 500; i++)
			{
				d.Tick(i % 170 < 100, Open, Wait, Close);
				Assert.That(d.Openness, Is.InRange(0, 1024));
			}
		}
	}
}
