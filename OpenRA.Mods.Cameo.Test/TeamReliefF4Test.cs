#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class TeamReliefF4Test
	{
		[TestCase(2538, 450, 1904)]
		[TestCase(10700, 500, 8025)]
		public void SmallDraftWaitsForReinforcements(int need, int spare, int expected)
		{
			var floor = DefendTwo.ReliefFloor(need, 75);
			Assert.That(floor, Is.EqualTo(expected));
			Assert.That(DefendTwo.ReliefQuota(spare, floor, spare, need, 0), Is.Zero);
			Assert.That(DefendTwo.ReliefQuota(spare, floor, floor, need, 0), Is.EqualTo(floor));
		}

		[Test]
		public void CommitCannotJustifyAFragment()
		{
			Assert.That(DefendTwo.ReliefQuota(1, 750, 900, 1000, 251), Is.Zero);
			Assert.That(DefendTwo.ReliefQuota(1, 750, 900, 1000, 250), Is.EqualTo(750));
			Assert.That(DefendTwo.ReliefQuota(0, 750, 900, 1000, 1000), Is.Zero);
			Assert.That(DefendTwo.ReliefQuota(23, 0, 23, 1000, 0), Is.EqualTo(23));
			Assert.That(DefendTwo.ReliefFloor(long.MaxValue, 100), Is.EqualTo(long.MaxValue));
		}

		[Test]
		public void LastTimelyTickCounts()
		{
			Assert.That(DefendTwo.Timely(10000, 10, 10), Is.True);
			Assert.That(DefendTwo.Timely(10001, 10, 10), Is.False);
			Assert.That(DefendTwo.Timely(1, 10, 0), Is.False);
			Assert.That(DefendTwo.Timely(0, 0, 10), Is.False);
			Assert.That(DefendTwo.Timely(long.MaxValue, int.MaxValue, 2), Is.True);
		}
	}
}
