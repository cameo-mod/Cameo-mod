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
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Retail damage thresholds. GameData.ini UnitDamagedThreshold 0.7 and UnitReallyDamagedThreshold 0.35; ActiveBody.cpp calcDamageState
	/// treats a ratio above a threshold as the better state, so exactly 70 percent is already damaged and exactly 35 percent already really damaged.</summary>
	[TestFixture]
	public sealed class GeneralsHealthTest
	{
		const int Max = 1000;

		static DamageState State(int percentTimes10, int damaged = 70, int really = 35) =>
			GeneralsHealth.StateFor(Max * percentTimes10 / 1000, Max, damaged, really);

		[TestCase(1000, DamageState.Undamaged)]
		[TestCase(999, DamageState.Light)]
		[TestCase(710, DamageState.Light)]
		[TestCase(701, DamageState.Light)]
		[TestCase(700, DamageState.Heavy)]
		[TestCase(699, DamageState.Heavy)]
		[TestCase(360, DamageState.Heavy)]
		[TestCase(351, DamageState.Heavy)]
		[TestCase(350, DamageState.Critical)]
		[TestCase(349, DamageState.Critical)]
		[TestCase(1, DamageState.Critical)]
		[TestCase(0, DamageState.Dead)]
		public void RetailThresholds(int hp, DamageState expected)
		{
			Assert.That(GeneralsHealth.StateFor(hp, Max, 70, 35), Is.EqualTo(expected));
		}

		[TestCase(71, DamageState.Light)]
		[TestCase(70, DamageState.Heavy)]
		[TestCase(36, DamageState.Heavy)]
		[TestCase(35, DamageState.Critical)]
		public void LeadsFourPercentages(int percent, DamageState expected)
		{
			Assert.That(State(percent * 10), Is.EqualTo(expected));
		}

		[Test]
		public void MediumIsNeverUsed()
		{
			for (var hp = 0; hp <= Max; hp++)
				Assert.That(GeneralsHealth.StateFor(hp, Max, 70, 35), Is.Not.EqualTo(DamageState.Medium));
		}

		[Test]
		public void StatesOnlyWorsenAsHealthFalls()
		{
			var last = DamageState.Undamaged;
			for (var hp = Max; hp >= 1; hp--)
			{
				var s = GeneralsHealth.StateFor(hp, Max, 70, 35);
				Assert.That(s, Is.GreaterThanOrEqualTo(last));
				last = s;
			}
		}

		// Infantry: retail's wounded stance is the REALLYDAMAGED art, so the tool gives them the damaged threshold 35 as well.
		[TestCase(36, DamageState.Light)]
		[TestCase(35, DamageState.Critical)]
		public void InfantryUseTheReallyDamagedThresholdForBoth(int percent, DamageState expected)
		{
			Assert.That(State(percent * 10, 35, 35), Is.EqualTo(expected));
		}

		[Test]
		public void LargeHitPointsDoNotOverflow()
		{
			Assert.That(GeneralsHealth.StateFor(int.MaxValue / 2, int.MaxValue - 1, 70, 35), Is.EqualTo(DamageState.Heavy));
		}
	}
}
