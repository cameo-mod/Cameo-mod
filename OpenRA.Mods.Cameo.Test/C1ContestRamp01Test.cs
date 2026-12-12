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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// C1 slices 1-2 (design 02 section 3.1): the pure contest ramp. The points here are the design's record as test inputs; production reads them
	// through the learned rows (SquadManagerBotModuleCA.ContestRamp.cs), never from this class.
	[TestFixture]
	public sealed class C1ContestRamp01Test
	{
		static readonly ContestRampCA.Ramp Record = new(2850, 4500, 6750, 3, 8, 24);

		// Flat before point 1 (its units), exact at each point, flat after point 3 (its units).
		[Test]
		public void TheRampIsFlatOutsideTheThreePointsAndExactAtThem()
		{
			Assert.That(ContestRampCA.UnitsAt(Record, -100), Is.EqualTo(3), "before point 1: point 1's units");
			Assert.That(ContestRampCA.UnitsAt(Record, 2850), Is.EqualTo(3));
			Assert.That(ContestRampCA.UnitsAt(Record, 4500), Is.EqualTo(8));
			Assert.That(ContestRampCA.UnitsAt(Record, 6750), Is.EqualTo(24));
			Assert.That(ContestRampCA.UnitsAt(Record, 9000), Is.EqualTo(24), "after point 3: flat, no ceiling beyond it");
		}

		// Linear between the points, integer maths (the fraction truncates toward zero).
		[Test]
		public void TheRampIsLinearBetweenItsPoints()
		{
			Assert.That(ContestRampCA.UnitsAt(Record, 3675), Is.EqualTo(5), "3 + 5 x 825 / 1650 = 3 + 2.5, truncated: 5");
			Assert.That(ContestRampCA.UnitsAt(Record, 5625), Is.EqualTo(16), "8 + 16 x 1125 / 2250 = 16");
		}

		// A tier scales the points by its bar over the Hard bar (passed in, not a constant), rounded half up; bar 0 has no order.
		[Test]
		public void TierUnitsScaleByTheTierBarOverTheHardBarRoundedHalfUp()
		{
			Assert.That(ContestRampCA.TierUnits(24, 12, 12), Is.EqualTo(24), "Hard: the points as written");
			Assert.That(ContestRampCA.TierUnits(3, 6, 12), Is.EqualTo(2), "3 x 6 / 12 = 1.5, rounded half up: 2");
			Assert.That(ContestRampCA.TierUnits(24, 6, 6), Is.EqualTo(24), "a retuned Hard bar of 6 keeps the Hard units as the reference");
			Assert.That(ContestRampCA.TierUnits(3, 0, 12), Is.EqualTo(0), "a tier with bar 0 has no contest order");
			Assert.That(ContestRampCA.TierUnits(3, 6, 0), Is.EqualTo(0), "no positive Hard bar: no scale, no order");
			Assert.That(ContestRampCA.TierUnits(-4, 12, 12), Is.EqualTo(0), "a negative unit count reads as 0");
		}

		// The value floor is tier units x WaveMinValue / WaveMinUnits (Hard: 500 per unit); bar 0 has no floor.
		[Test]
		public void TheValueFloorIsTheTierUnitsAtTheTierValuePerUnit()
		{
			Assert.That(ContestRampCA.ValueFloor(24, 12, 6000), Is.EqualTo(12000), "Hard: 500 per unit");
			Assert.That(ContestRampCA.ValueFloor(24, 0, 6000), Is.EqualTo(0), "bar 0: no floor");
		}
	}
}
