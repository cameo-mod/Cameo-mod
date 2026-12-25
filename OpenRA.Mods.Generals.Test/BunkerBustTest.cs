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
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public sealed class BunkerBustTest
	{
		[Test]
		public void OnlyBuildingsWithUnitsInsideAreBusted()
		{
			// isBustable(): garrisons and tunnels TRUE; OpenContain and everything built on it (vehicles, the Internet Center) FALSE
			Assert.That(GeneralsBunkerBustRules.Bustable(true, true, false), Is.True);
			Assert.That(GeneralsBunkerBustRules.Bustable(true, true, true), Is.False);
			Assert.That(GeneralsBunkerBustRules.Bustable(false, true, false), Is.False);
			Assert.That(GeneralsBunkerBustRules.Bustable(true, false, false), Is.False);
		}

		[Test]
		public void OccupantsTakeAFlatHundredAndInfantryHalfAgain()
		{
			// damageInfo.in.m_amount = 100.0f, pack health 120 x retail; HumanArmor PARTICLE_BEAM 150%
			Assert.That(GeneralsBunkerBustRules.Damage(12000, false, 150), Is.EqualTo(12000));
			Assert.That(GeneralsBunkerBustRules.Damage(12000, true, 150), Is.EqualTo(18000));

			// a Rebel (120 retail) dies of it, a Ranger (180 retail) does not
			Assert.That(GeneralsBunkerBustRules.Damage(12000, true, 150), Is.GreaterThan(14400));
			Assert.That(GeneralsBunkerBustRules.Damage(12000, true, 150), Is.LessThan(21600));
		}
	}
}
