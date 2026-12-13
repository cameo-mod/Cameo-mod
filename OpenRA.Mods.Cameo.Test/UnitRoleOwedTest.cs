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
	// R3 (b): the owed accumulator's pure step. Priority only, bounded by the horizon.
	[TestFixture]
	public sealed class UnitRoleOwedTest
	{
		[Test]
		public void APickedRoleOwesOneLessThanItsShare()
		{
			Assert.That(RoleOwed.Step(0, 0.5, false, 20), Is.EqualTo(0.5));
			Assert.That(RoleOwed.Step(0.5, 0.5, true, 20), Is.EqualTo(0));
		}

		[Test]
		public void OwedSaturatesAtTheHorizon()
		{
			Assert.That(RoleOwed.Step(19.9, 0.5, false, 20), Is.EqualTo(20));
		}

		[Test]
		public void OwedNeverGoesBelowZero()
		{
			Assert.That(RoleOwed.Step(0, 0, true, 20), Is.EqualTo(0));
		}

		[Test]
		public void TheBoostScalesWithTheHorizonAndStaysWithinOneHundred()
		{
			Assert.That(RoleOwed.BoostPct(0, 20), Is.EqualTo(0));
			Assert.That(RoleOwed.BoostPct(10, 20), Is.EqualTo(50));
			Assert.That(RoleOwed.BoostPct(20, 20), Is.EqualTo(100));
			Assert.That(RoleOwed.BoostPct(500, 20), Is.EqualTo(100));
		}

		[Test]
		public void AnAlternatingPairStaysBounded()
		{
			double a = 0, b = 0;
			for (var i = 0; i < 100; i++)
			{
				var pickA = i % 2 == 0;
				a = RoleOwed.Step(a, 0.5, pickA, 20);
				b = RoleOwed.Step(b, 0.5, !pickA, 20);
				Assert.That(a, Is.InRange(0, 20));
				Assert.That(b, Is.InRange(0, 20));
			}
		}
	}
}
