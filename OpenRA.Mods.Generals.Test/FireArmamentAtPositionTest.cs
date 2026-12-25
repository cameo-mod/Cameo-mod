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
	/// <summary>The Comanche's Fire Rocket Pods button (retail Command_AmericaVehicleComancheFireRocketPods): the volley timeline and the time one burst can take.</summary>
	[TestFixture]
	public sealed class FireArmamentAtPositionTest
	{
		static PodVolleyEvent Run(PodVolleyClock c, int maxTicks, bool inRange, bool fireEveryTick, int burstDoneAt, out int ticks)
		{
			var last = PodVolleyEvent.None;
			ticks = 0;
			while (ticks < maxTicks && c.Phase != PodVolleyPhase.Done)
			{
				ticks++;
				var e = c.Tick(inRange, fireEveryTick, burstDoneAt > 0 && ticks >= burstDoneAt);
				if (e != PodVolleyEvent.None)
					last = e;
			}

			return last;
		}

		[Test]
		public void AVolleyInRangeStartsAtOnceAndEndsWhenTheBurstIsDone()
		{
			var c = new PodVolleyClock(600, 300);
			var last = Run(c, 1000, true, true, 10, out var ticks);
			Assert.That(last, Is.EqualTo(PodVolleyEvent.Completed));
			Assert.That(ticks, Is.EqualTo(10));
			Assert.That(c.Fired, Is.True);
		}

		[Test]
		public void ShotsFiredOnTheTickTheTargetComesInRangeCount()
		{
			var c = new PodVolleyClock(600, 300);
			Assert.That(c.Tick(true, true, false), Is.EqualTo(PodVolleyEvent.Started));
			Assert.That(c.Fired, Is.True);
			Assert.That(c.CanInterrupt, Is.False);
		}

		[Test]
		public void AUnitThatNeverGetsInRangeGivesTheVolleyBack()
		{
			var c = new PodVolleyClock(50, 300);
			var last = Run(c, 1000, false, false, 0, out var ticks);
			Assert.That(last, Is.EqualTo(PodVolleyEvent.Aborted));
			Assert.That(ticks, Is.EqualTo(50));
			Assert.That(c.Fired, Is.False);
			Assert.That(c.CanInterrupt, Is.True);
		}

		[Test]
		public void AnArmamentThatNeverFiresGivesTheVolleyBackWhenTheBudgetRunsOut()
		{
			var c = new PodVolleyClock(600, 120);
			var last = Run(c, 1000, true, false, 0, out var ticks);
			Assert.That(last, Is.EqualTo(PodVolleyEvent.Aborted));
			Assert.That(c.Fired, Is.False);
			Assert.That(ticks, Is.EqualTo(121));
		}

		[Test]
		public void AVolleyThatFiredButNeverReportedTheEndStillSpendsTheCharge()
		{
			var c = new PodVolleyClock(600, 120);
			var last = Run(c, 1000, true, true, 0, out var ticks);
			Assert.That(last, Is.EqualTo(PodVolleyEvent.Completed));
			Assert.That(c.Fired, Is.True);
			Assert.That(ticks, Is.EqualTo(121));
		}

		[Test]
		public void ABurstEndWithNoShotDoesNotCompleteTheVolley()
		{
			var c = new PodVolleyClock(600, 50);
			c.Tick(true, false, false);
			Assert.That(c.Tick(true, false, true), Is.EqualTo(PodVolleyEvent.None));
			Assert.That(c.Phase, Is.EqualTo(PodVolleyPhase.Fire));
		}

		[Test]
		public void ADoneClockStaysQuiet()
		{
			var c = new PodVolleyClock(5, 5);
			Run(c, 100, false, false, 0, out _);
			Assert.That(c.Tick(true, true, true), Is.EqualTo(PodVolleyEvent.None));
			Assert.That(c.Phase, Is.EqualTo(PodVolleyPhase.Done));
		}

		[TestCase(20, new[] { 6 }, 100, 214)]
		[TestCase(1, new[] { 6 }, 100, 100)]
		[TestCase(0, new[] { 6 }, 100, 100)]
		[TestCase(4, new[] { 3, 5, 7 }, 10, 25)]
		[TestCase(4, null, 10, 10)]
		[TestCase(3, new[] { 4 }, -5, 8)]
		public void TheFireBudgetAddsTheDelaysBetweenShotsToTheSlack(int burst, int[] delays, int slack, int expected)
		{
			Assert.That(PodVolleyRules.FireBudget(burst, delays, slack), Is.EqualTo(expected));
		}
	}
}
