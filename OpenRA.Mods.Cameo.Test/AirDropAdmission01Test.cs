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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class AirDropAdmission01Test
	{
		[TestCase(true, true, false, 0, false, false, true)]
		[TestCase(true, true, true, 1, true, false, true)]
		[TestCase(true, true, true, 2, false, true, false)]
		[TestCase(true, true, true, 1, true, true, false)]
		[TestCase(true, false, false, 0, false, false, false)]
		[TestCase(false, true, false, 0, false, false, false)]
		[TestCase(true, true, true, 0, false, false, false)]
		public void Derive(bool aircraft, bool passengers, bool attack, int weapons, bool heals, bool damaging, bool expected)
		{
			Assert.That(AirDropAdmissionCA.Eligible(aircraft, passengers, attack, weapons, heals, damaging), Is.EqualTo(expected));
		}

		[TestCase(24000, 0, true, false, true)]
		[TestCase(23999, 0, true, false, false)]
		[TestCase(24000, 1, true, false, false)]
		[TestCase(24000, 0, false, false, false)]
		[TestCase(24000, 0, true, true, false)]
		public void NeverBorrowsTheMinimumPackage(int army, int raid, bool approved, bool occupied, bool expected)
		{
			Assert.That(AirDropAdmissionCA.Fits(army, raid, 6000, 60, approved, occupied), Is.EqualTo(expected));
		}

		[Test]
		public void ParkedAndWaitingDoNotBlockGroundRaids()
		{
			Assert.That(AirDropAdmissionCA.GroundCharge(false, false, 6000), Is.Zero);
			Assert.That(AirDropAdmissionCA.GroundCharge(true, true, 6000), Is.Zero);
			Assert.That(AirDropAdmissionCA.GroundCharge(true, false, 6000), Is.EqualTo(6000));
		}

		[Test]
		public void OnePackageOnlyInRaidColumn()
		{
			var plan = ArmyPlanCA.Assign([], 12, 24000, 25, 3, 6000);
			Assert.That(plan.HarassValue, Is.EqualTo(6000));
			Assert.That(plan.HarassCapValue, Is.EqualTo(6000));
			Assert.That(plan.MainValue, Is.EqualTo(24000));
			Assert.That(plan.MainUnits, Is.EqualTo(12));
		}
	}
}
