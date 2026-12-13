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

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// R3 (d): the neutral snapshot of the unit-roll table is today's priors. A table with no learner override returns exactly the values it was built with
	// (the yaml priors), and clearing an override restores the prior. The constructor defaults below are the priors the Info fields default to.
	[TestFixture]
	public sealed class UnitRollNeutralSnapshotTest
	{
		static readonly Dictionary<string, int> Fractions = new() { ["e1"] = 30, ["t1"] = 20 };
		static readonly Dictionary<string, int> Bias = new() { ["hard.infantry"] = 120 };
		static readonly Dictionary<string, int> BiasLate = new() { ["hard.infantry"] = 80 };
		static readonly Dictionary<string, int> Strengths = new() { ["composition"] = 50 };

		[Test]
		public void ANeutralTableReturnsTheYamlPriors()
		{
			var t = new UnitRollTable(Fractions, Bias, BiasLate, Strengths, 5, 9000);

			Assert.That(t.Overrides, Is.Empty, "the neutral snapshot holds no learner override");
			Assert.That(t.Fraction("e1"), Is.EqualTo(30));
			Assert.That(t.Fraction("unlisted"), Is.EqualTo(0), "an unlisted type reads 0");
			Assert.That(t.Strength("composition"), Is.EqualTo(50));
			Assert.That(t.FloorPct, Is.EqualTo(5));
			Assert.That(t.RampTicks, Is.EqualTo(9000));
			Assert.That(t.BiasPct("hard", "infantry", 0), Is.EqualTo(120), "the early bias at tick 0");
			Assert.That(t.BiasPct("hard", "infantry", 9000), Is.EqualTo(80), "the late bias at the ramp end");
		}

		[Test]
		public void TheConstructorDefaultsAreThePriors()
		{
			var t = new UnitRollTable(null, null, null, null, 5, 0);

			Assert.That(t.FirstBoost, Is.EqualTo(8));
			Assert.That(t.FirstRampTicks, Is.EqualTo(3000));
			Assert.That(t.FirstCap, Is.EqualTo(64));
			Assert.That(t.CoreFocusSharePct, Is.EqualTo(0));
			Assert.That(t.CoreFocusCount, Is.EqualTo(3));
			Assert.That(t.CoreFocusMaxPct, Is.EqualTo(800));
			Assert.That(t.CoreFocusBankPct, Is.EqualTo(30));
			Assert.That(t.TechLeanTopPct, Is.EqualTo(0));
			Assert.That(t.TechLeanBankPct, Is.EqualTo(30));
			Assert.That(t.TechLeanStartTicks, Is.EqualTo(t.RampTicks), "the tech start is the ramp while no override exists");
			Assert.That(t.FirstDueTicks, Is.EqualTo(3000));
			Assert.That(t.FirstDueCash, Is.EqualTo(0));
		}

		[Test]
		public void AnOverrideMovesTheValueAndClearingRestoresThePrior()
		{
			var t = new UnitRollTable(Fractions, null, null, null, 5, 0);

			t.Override(UnitRollTable.FloorKey, 9);
			Assert.That(t.FloorPct, Is.EqualTo(9));
			t.ClearOverride(UnitRollTable.FloorKey);
			Assert.That(t.FloorPct, Is.EqualTo(5), "clearing restores the yaml prior");
			Assert.That(t.Overrides, Is.Empty);
		}

		[Test]
		public void EveryValueIsClampedToTheFixedBounds()
		{
			var t = new UnitRollTable(Fractions, null, null, null, 5, 0);

			t.Override(UnitRollTable.FloorKey, -4);
			Assert.That(t.FloorPct, Is.EqualTo(0), "a negative override reads 0");
			t.Override(UnitRollTable.FloorKey, 2_000_000);
			Assert.That(t.FloorPct, Is.EqualTo(UnitRollTable.MaxValue), "a runaway override reads the fixed maximum");
		}
	}
}
