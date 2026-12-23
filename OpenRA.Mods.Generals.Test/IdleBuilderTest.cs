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

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Zero Hour's idle builder (DozerAIUpdate.cpp 1111-1143): after 5 s with nothing to do it mends its own damaged buildings, then clears mines.</summary>
	[TestFixture]
	public sealed class IdleBuilderTest
	{
		[Test]
		public void AUnitLooksOnlyAfterItsWaitingTime()
		{
			Assert.That(GeneralsIdleBuilderRules.Due(150, 150), Is.False);
			Assert.That(GeneralsIdleBuilderRules.Due(151, 150), Is.True);
		}

		[TestCase(UnitStance.AttackAnything, true)]
		[TestCase(UnitStance.Defend, false)]
		[TestCase(UnitStance.ReturnFire, false)]
		[TestCase(UnitStance.HoldFire, false)]
		public void AUnitToldToHoldDoesNotWalk(UnitStance stance, bool walks)
		{
			Assert.That(GeneralsIdleBuilderRules.MayWalk(stance), Is.EqualTo(walks));
		}

		[Test]
		public void AUnitWithoutAStanceWalks()
		{
			Assert.That(GeneralsIdleBuilderRules.MayWalk(null), Is.True);
		}

		[Test]
		public void TheComputerPlayerLooksTwiceAsFar()
		{
			Assert.That(GeneralsIdleBuilderRules.Range(5120, 200, false), Is.EqualTo(5120));
			Assert.That(GeneralsIdleBuilderRules.Range(5120, 200, true), Is.EqualTo(10240));
		}

		[TestCase(true, true, 50, 100, false, true)]
		[TestCase(false, true, 50, 100, false, false)]
		[TestCase(true, false, 50, 100, false, false)]
		[TestCase(true, true, 100, 100, false, false)]
		[TestCase(true, true, 0, 100, false, false)]
		[TestCase(true, true, 50, 100, true, false)]
		public void OnlyAnOwnDamagedStandingBuildingIsMended(bool own, bool building, int hp, int maxHP, bool unfinished, bool mended)
		{
			Assert.That(GeneralsIdleBuilderRules.Mendable(own, building, hp, maxHP, unfinished), Is.EqualTo(mended));
		}

		[Test]
		public void TheNearestNotYetDoneIsNext()
		{
			var found = new (long, uint)[] { (900, 7), (400, 9), (400, 4), (100, 2) };
			Assert.That(GeneralsIdleBuilderRules.Nearest(found, new HashSet<uint>()), Is.EqualTo(3));
			Assert.That(GeneralsIdleBuilderRules.Nearest(found, new HashSet<uint> { 2 }), Is.EqualTo(2));
			Assert.That(GeneralsIdleBuilderRules.Nearest(found, new HashSet<uint> { 2, 4, 7, 9 }), Is.EqualTo(-1));
		}
	}
}
