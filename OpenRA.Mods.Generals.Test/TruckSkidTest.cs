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
	/// <summary>A truck skids as a turn begins, not while it goes on turning.</summary>
	[TestFixture]
	public sealed class TruckSkidTest
	{
		[Test]
		public void ALongTurnSkidsOnce()
		{
			var clock = new GeneralsSkidClock(10, 75);
			var skids = 0;
			for (var tick = 0; tick < 200; tick++)
				if (clock.Tick(true))
					skids++;

			Assert.That(skids, Is.EqualTo(1));
		}

		[Test]
		public void AWiggleInsideTheSettleTimeIsTheSameTurn()
		{
			var clock = new GeneralsSkidClock(10, 0);
			Assert.That(clock.Tick(true), Is.True);
			Assert.That(clock.Tick(false), Is.False);
			Assert.That(clock.Tick(true), Is.False);
		}

		[Test]
		public void TheSkidEndsWithTheTurn()
		{
			var clock = new GeneralsSkidClock(10, 0, 2);
			Assert.That(clock.Tick(true), Is.True);
			Assert.That(clock.Tick(false), Is.False);
			Assert.That(clock.Ended, Is.False, "one straight tick is inside the turn");
			clock.Tick(false);
			Assert.That(clock.Ended, Is.True);
			clock.Tick(false);
			Assert.That(clock.Ended, Is.False, "it ends once");
		}

		[Test]
		public void DrivingStraightEndsNothing()
		{
			var clock = new GeneralsSkidClock(10, 0, 2);
			for (var i = 0; i < 30; i++)
			{
				clock.Tick(false);
				Assert.That(clock.Ended, Is.False);
			}
		}

		[Test]
		public void ASecondTurnWaitsForTheInterval()
		{
			var clock = new GeneralsSkidClock(2, 20);
			Assert.That(clock.Tick(true), Is.True);
			for (var i = 0; i < 5; i++)
				clock.Tick(false);

			Assert.That(clock.Tick(true), Is.False);
			for (var i = 0; i < 20; i++)
				clock.Tick(false);

			Assert.That(clock.Tick(true), Is.True);
		}
	}
}
