#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// POWER-FIRST-REFINERY-01 (game 1, T2): a refinery short of the power floor. The floor's own answer decides between the refinery and its plant.
	public sealed partial class PowerHardFloorOwner05Test
	{
		[Test]
		public void NeverOwnedRefineryShortOfTheFloorGetsThePlant()
		{
			// Supply above the floor of the standing load, so S1 wants no plant, yet below the floor with the refinery.
			var floor = (int)PowerArbiter.HardFloorTarget(1000, 1000, 0);
			var f = new Fixture(floor + 1, 1000, 500);
			f.Grant(true);
			var refinery = f.Item(Refinery);
			Assert.That(f.Owner.RefineryEverOwned, Is.False);
			Assert.That(f.Plant(f.Build), Is.Null, "S1 offers no plant: only A5 can start one");
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, refinery, null), Is.EqualTo(false), "no exemption: the refinery may be swapped");
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, refinery), Is.SameAs(f.Item(Cheap)));
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, f.Item(Cheap), refinery), Is.EqualTo(true));
		}

		[Test]
		public void LostRefineryWithAnAffordablePlantGetsThePlant()
		{
			var f = new Fixture(1000, 2000, 350, historicalLoss: true);
			f.Defence.PrerequisitesUnavailable(Mixed);
			f.Grant(true);
			var refinery = f.Item(Refinery);
			Assert.That(f.Owner.RefineryEverOwned, Is.True);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, refinery, null), Is.EqualTo(false), "no exemption: the refinery may be swapped");
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, refinery), Is.SameAs(f.Item(Cheap)));
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, f.Item(Cheap), refinery), Is.EqualTo(true));
		}

		[Test]
		public void LostRefineryWithNoAffordablePlantGoesItself()
		{
			var f = new Fixture(1000, 2000, 349, historicalLoss: true);
			f.Defence.PrerequisitesUnavailable(Mixed);
			f.Grant(true);
			var refinery = f.Item(Refinery);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, refinery), Is.Null);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, refinery, null), Is.EqualTo(true), "the exemption holds: the refinery starts");
		}
	}
}
