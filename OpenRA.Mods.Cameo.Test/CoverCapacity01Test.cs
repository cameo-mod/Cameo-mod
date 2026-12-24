#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CoverCapacity01Test
	{
		[TestCase(0, 9)]
		[TestCase(10, 19)]
		[TestCase(30, 39)]
		public void OnlyOpenAssetsLiftTheCeiling(int gaps, int expected)
		{
			Assert.That(CoverCapacityCA.Ceiling(9, gaps), Is.EqualTo(expected));
			Assert.That(CoverCapacityCA.Extra(9, expected, gaps, 50000, 3000, 500, 35), Is.False);
		}

		[Test]
		public void CommittedIncludesTheQueueAndTheNewStart()
		{
			Assert.That(CoverCapacityCA.Extra(9, 9, 1, 10000, 2500 + 500, 500, 35), Is.True);
			Assert.That(CoverCapacityCA.Extra(9, 9, 1, 10000, 2500 + 501, 500, 35), Is.False);
			Assert.That(CoverCapacityCA.Extra(9, 9, 0, 10000, 1000, 500, 35), Is.False);
			Assert.That(CoverCapacityCA.Priority(0, false, 999999), Is.LessThan(CoverCapacityCA.Priority(1, true, 1)));
			Assert.That(CoverCapacityCA.Priority(1, false, 400), Is.GreaterThan(CoverCapacityCA.Priority(1, false, 16)));
			Assert.That(CoverCapacityCA.Current(10, 759, 3, 3), Is.True);
			Assert.That(CoverCapacityCA.Current(10, 760, 3, 3), Is.False);
			Assert.That(CoverCapacityCA.Current(10, 11, 3, 4), Is.False);
			var turtle = DefenceCapCA.Cap(3, 6, 1, true, 200);
			Assert.That(CoverCapacityCA.Ceiling(turtle, 0), Is.EqualTo(turtle));
		}
	}
}
