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
	/// <summary>Retail's announcer rates at 30 ticks a second: low power at most every 120 seconds; insufficient funds at a click while broke, and at most
	/// once every 30 seconds for production running dry.</summary>
	[TestFixture]
	public sealed class AnnouncerIntervalsTest
	{
		[TestCase(false, 100, null, false)]
		[TestCase(true, 100, null, true)]
		[TestCase(true, 3699, 100, false)]
		[TestCase(true, 3700, 100, true)]
		[TestCase(false, 9000, 100, false)]
		public void LowPowerIsSaidAtMostOncePerInterval(bool low, int tick, int? lastSaid, bool expected)
		{
			Assert.That(GeneralsAnnouncerRules.LowPowerDue(low, tick, lastSaid, 3600), Is.EqualTo(expected));
		}

		[Test]
		public void FiveDryQueuesForTwoMinutesGiveAtMostFourLines()
		{
			var clock = new GeneralsFundsClock(150, 900);
			var lines = 0;
			for (var tick = 0; tick < 3600; tick++)
			{
				// five queues queued once, then money trickling in and running out again every few ticks
				var dry = tick % 5 != 0;
				if (clock.Due(tick, dry, dry, 5))
					lines++;
			}

			Assert.That(lines, Is.LessThanOrEqualTo(4));
			Assert.That(lines, Is.GreaterThan(0));
		}

		[Test]
		public void AClickWhileBrokeIsSaidButNotWithinFiveSecondsOfTheLast()
		{
			var clock = new GeneralsFundsClock(150, 900);
			Assert.That(clock.Due(10, true, false, 1), Is.True);
			Assert.That(clock.Due(100, true, false, 2), Is.False);
			Assert.That(clock.Due(200, true, false, 3), Is.True);
			Assert.That(clock.Due(400, false, false, 4), Is.False);
		}
	}
}
