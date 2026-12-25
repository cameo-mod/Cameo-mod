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
	// ZERG-CRAWL-GOAL-01. Cells of the game of 2026-12-25 in which six colonies went behind the base.
	[TestFixture]
	public class ZergCrawlGoal01Test
	{
		static readonly CPos Home = new(10, 44);
		static readonly CPos Front = new(90, 28);
		static readonly CPos Rear = new(9, 61);
		static readonly CPos Forward = new(45, 32);
		static readonly CPos FarForward = new(80, 30);

		[Test]
		public void AStandingGoalIsTheOnlyGoal()
		{
			Assert.That(CreepLinkCA.ColonyGoals(Forward, [Rear, FarForward], Home, Front), Is.EqualTo(new[] { Forward }));
			Assert.That(CreepLinkCA.ColonyGoals(Rear, [Forward], Home, Front), Is.EqualTo(new[] { Rear }), "a rear field the planner committed to is still served");
		}

		[Test]
		public void WithoutAGoalForwardFieldsComeInThePlannersOrderAndNoRearField()
		{
			Assert.That(CreepLinkCA.ColonyGoals(null, [Rear, Forward, FarForward], Home, Front), Is.EqualTo(new[] { Forward, FarForward }));
			Assert.That(CreepLinkCA.ColonyGoals(null, [FarForward, Rear, Forward], Home, Front), Is.EqualTo(new[] { FarForward, Forward }));
		}

		[Test]
		public void ARearFieldStaysWhenItIsTheOnlyOne()
		{
			Assert.That(CreepLinkCA.ColonyGoals(null, [Rear], Home, Front), Is.EqualTo(new[] { Rear }));
			Assert.That(CreepLinkCA.ColonyGoals(null, [], Home, Front), Is.Empty);
		}

		[Test]
		public void AFieldOnTheSideOfTheHomeIsNotRear()
		{
			var side = new CPos(12, 24);
			Assert.That(CreepLinkCA.ColonyGoals(null, [side, Rear], Home, Front), Is.EqualTo(new[] { side }));
		}
	}
}
