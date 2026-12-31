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
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>The Bomb Truck under a person's attack order: when arriving sets it off.</summary>
	[TestFixture]
	public sealed class GeneralsDirectAttackTest
	{
		[Test]
		public void ArrivingAtAnOrderedTargetLightsItOnce()
		{
			var arrival = new GeneralsDirectArrival();
			Assert.That(arrival.Step(true, false, true, true), Is.True);
			Assert.That(arrival.Step(true, false, true, true), Is.False, "once");
		}

		[Test]
		public void AttacksTheTruckStartsItselfNeverLightIt()
		{
			// attack-move, guard, hitting back, automatic targeting and whatever it takes on after a target died: none of them is ordered
			var arrival = new GeneralsDirectArrival();
			Assert.That(arrival.Step(true, false, false, true), Is.False, "not ordered");
			Assert.That(arrival.Step(false, false, true, true), Is.False, "not an attack: attack-move, guard or a plain move");
		}

		[Test]
		public void AnOrderStillOnTheWayOrReplacedNeverLightsIt()
		{
			var arrival = new GeneralsDirectArrival();
			Assert.That(arrival.Step(true, false, true, false), Is.False, "on the way");
			Assert.That(arrival.Step(true, true, true, true), Is.False, "replaced by another order");
			Assert.That(arrival.Step(true, false, true, true), Is.True, "a later order still counts");
		}
	}
}
