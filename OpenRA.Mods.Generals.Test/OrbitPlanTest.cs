#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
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
	[TestFixture]
	public sealed class OrbitPlanTest
	{
		[TestCase(0)]
		[TestCase(-5)]
		public void NoOrbitWhenNotAsked(int ticks)
		{
			Assert.That(OrbitPlan.Offsets(200, 3072, ticks), Is.Empty);
		}

		[Test]
		public void NoOrbitWithoutARadius()
		{
			Assert.That(OrbitPlan.Offsets(200, 0, 450), Is.Empty);
		}

		// The Zero Hour Spectre Gunship levels at 30 ticks per second: 10, 15 and 20 seconds.
		[TestCase(300)]
		[TestCase(450)]
		[TestCase(600)]
		public void PlanLastsAtLeastTheRequestedTime(int ticks)
		{
			const int Speed = 200, Radius = 3072;
			var offsets = OrbitPlan.Offsets(Speed, Radius, ticks);

			// Each leg is a chord of the eight-sided circle; the time is the sum of the leg lengths over the speed.
			var flown = 0;
			for (var i = 1; i < offsets.Length; i++)
				flown += (offsets[i] - offsets[i - 1]).Length;

			Assert.That(flown / Speed, Is.GreaterThanOrEqualTo(ticks * 9 / 10),
				"the plan must not be much shorter than the orbit time asked for");
			Assert.That(flown / Speed, Is.LessThanOrEqualTo(ticks * 12 / 10 + 20),
				"nor much longer");
		}

		[Test]
		public void EveryWaypointSitsOnTheCircle()
		{
			foreach (var o in OrbitPlan.Offsets(200, 3072, 450))
				Assert.That(o.Length, Is.EqualTo(3072).Within(40));
		}

		[Test]
		public void LongerOrbitsAreLongerAndNeverShorterThanOneLap()
		{
			var ten = OrbitPlan.Offsets(200, 3072, 300).Length;
			var fifteen = OrbitPlan.Offsets(200, 3072, 450).Length;
			var twenty = OrbitPlan.Offsets(200, 3072, 600).Length;

			Assert.That(ten, Is.LessThan(fifteen));
			Assert.That(fifteen, Is.LessThan(twenty));
			Assert.That(OrbitPlan.Offsets(100000, 3072, 5).Length, Is.GreaterThanOrEqualTo(OrbitPlan.PointsPerLap + 1),
				"a very fast aircraft or a very short orbit still flies one lap");
		}
	}
}
