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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	public sealed partial class PowerHardFloorOwner05Test
	{
		static int FlipState(BaseBuilderBotModuleCA owner, string name)
		{
			var field = typeof(BaseBuilderBotModuleCA).GetField(name, Instance);
			Assert.That(field, Is.Not.Null, $"BaseBuilderBotModuleCA.{name}");
			return (int)field.GetValue(owner);
		}

		[Test]
		public void OwnerFlagFlipResetsTheCensusAndRefineryTokenAcrossTicks()
		{
			var f = new Fixture(1000, 2000, 349, historicalLoss: true);
			f.Defence.PrerequisitesUnavailable(Mixed);
			var tick = f.Build.Actor.World.WorldTick;
			var legacy = PowerArbiter.Assess(1000, 2000, 1000, 0, 1000, 2000);

			f.Grant(true);
			Assert.That(f.Owner.PowerAssessment.TargetSupply, Is.EqualTo(2400));
			Assert.That(f.Allows(f.Build, Refinery), Is.True);
			f.Issue(f.Build, Refinery);
			Assert.That(FlipState(f.Owner, "hardFloorCensusTick"), Is.EqualTo(tick));
			Assert.That(FlipState(f.Owner, "hardFloorRefineryToken"), Is.EqualTo(tick));
			Assert.That(f.Owner.PowerAssessment.ProjectedDemand, Is.EqualTo(2050));

			f.Advance();
			f.Grant(false);
			Assert.That(f.Owner.PowerAssessment, Is.EqualTo(legacy));
			Assert.That(f.Plant(f.Build), Is.Null);
			Assert.That(FlipState(f.Owner, "hardFloorCensusTick"), Is.EqualTo(-1));
			Assert.That(FlipState(f.Owner, "hardFloorRefineryToken"), Is.EqualTo(-1));
			Mount(f.Owner.PlayerPower, nameof(PowerManager.PowerDrained), 2100);

			f.Advance();
			f.Grant(true);
			Assert.That(FlipState(f.Owner, "hardFloorCensusTick"), Is.EqualTo(-1), "the callback marks the next census dirty");
			Assert.That(f.Owner.PowerAssessment.ProjectedDemand, Is.EqualTo(2100), "reads the live demand without the old sweep reservation");
			Assert.That(f.Owner.PowerAssessment.TargetSupply, Is.EqualTo(2520));
			Assert.That(FlipState(f.Owner, "hardFloorCensusTick"), Is.EqualTo(tick + 2));
			Assert.That(FlipState(f.Owner, "hardFloorRefineryToken"), Is.EqualTo(-1));
			Assert.That(f.Allows(f.Build, Refinery), Is.True, "the unreconciled pre-flip token does not gate the new visit");
		}
	}
}
