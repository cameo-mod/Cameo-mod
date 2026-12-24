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
	public class ReliefStrike01Test
	{
		[Test]
		public void StrikeMustArriveAndEitherSaveTimeOrBeatAnImpossibleRescue()
		{
			Assert.That(ReliefStrikeCA.Eta(901, 10), Is.EqualTo(91));
			Assert.That(ReliefStrikeCA.Eta(900, 0), Is.EqualTo(-1));
			Assert.That(ReliefStrikeCA.Faster(149, 100, 150, 200), Is.False);
			Assert.That(ReliefStrikeCA.Faster(150, 100, 150, 200), Is.True);
			Assert.That(ReliefStrikeCA.Faster(101, 100, 150, 100), Is.True);
			Assert.That(ReliefStrikeCA.Faster(151, 100, 150, 99), Is.False);
			Assert.That(ReliefStrikeCA.Faster(399, 100, 999, 500), Is.False);
		}

		[Test]
		public void OneWholeWaveCanGoWithoutAnotherWaveInReserve()
		{
			Assert.That(ReliefStrikeCA.Eligible(5, 1500, 5, 1500, 1000, 150), Is.True);
			Assert.That(ReliefStrikeCA.Eligible(4, 1500, 5, 1500, 1000, 150), Is.False);
			Assert.That(ReliefStrikeCA.Eligible(5, 1499, 5, 1500, 0, 150), Is.False);
			Assert.That(ReliefStrikeCA.Eligible(5, 1500, 5, 1500, 1001, 150), Is.False);
			Assert.That(ReliefStrikeCA.Eligible(5, 1500, 5, 1500, -1, 150), Is.False);
		}

		[TestCase(false, true, false, "A", 2, ReliefStrikeCA.Exit.Keep)]
		[TestCase(false, false, false, "A", 2, ReliefStrikeCA.Exit.Closed)]
		[TestCase(false, true, false, "A", 3, ReliefStrikeCA.Exit.Keep)]
		[TestCase(false, true, false, "A", 0, ReliefStrikeCA.Exit.Closed)]
		[TestCase(false, true, false, "B", 2, ReliefStrikeCA.Exit.Closed)]
		[TestCase(false, true, true, "A", 2, ReliefStrikeCA.Exit.Rescue)]
		[TestCase(true, true, true, "A", 2, ReliefStrikeCA.Exit.Home)]
		public void KeepOriginalStrikeWhileSameVictimHasASeenEnemy(bool home, bool fresh, bool falls,
			string victim, int enemy, ReliefStrikeCA.Exit expected)
		{
			Assert.That(ReliefStrikeCA.Decide(home, fresh, falls, "A", victim, 2, (uint)enemy), Is.EqualTo(expected));
		}
	}
}
