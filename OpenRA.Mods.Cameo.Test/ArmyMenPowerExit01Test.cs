#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ARMYMEN-POWER-EXIT-01: a player whose whole draw is zero cannot be short of power.
	[TestFixture]
	public sealed class ArmyMenPowerExit01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void AFactionThatDrawsNothingPassesAFloorAboveItsSupply()
		{
			// One 100-supply yard, no drawing building: a 115 floor refuses the pick by the sum, the exit admits it.
			Assert.That(PowerArbiter.Admits(true, 0, 100, 115), Is.False);
			Assert.That(PowerArbiter.NothingDraws(0, 0), Is.True);
		}

		[Test]
		public void TheNormalStartStillWaitsForItsPlant()
		{
			// Yard only, nothing draws yet: a barracks or refinery draws, so the floor still decides.
			Assert.That(PowerArbiter.NothingDraws(20, 0), Is.False);
			Assert.That(PowerArbiter.NothingDraws(30, 0), Is.False);
		}

		[Test]
		public void AnyDrainKeepsTheOldGates()
		{
			// A drainless pick while something live or queued draws.
			Assert.That(PowerArbiter.NothingDraws(0, 30), Is.False);
			Assert.That(PowerArbiter.NothingDraws(20, 30), Is.False);
		}

		[Test]
		public void EveryAdmissionGateAsksTheSameRule()
		{
			var manager = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(manager, Does.Contain("powerOk |= DrawsNothing(actorInfo);"));
			Assert.That(manager, Does.Contain("LowPowerBlocked(playerPower != null && !DrawsNothing(actor),"));
			Assert.That(manager, Does.Contain("&& PowerArbiter.NothingDraws(PowerArbiter.PowerChange(actor).Demand, baseBuilder.ProjectedPowerDemand);"));

			var floor = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.PowerHardFloor.cs");
			Assert.That(floor, Does.Contain("(candidateName != null && power.Supply <= 0 && PowerArbiter.NothingDraws(power.Demand, hardFloorDemand + hardFloorReservedDrain))"));
			Assert.That(floor, Does.Contain("return hardFloorProjectionKnown && !HardFloorFits(default);"), "the shortage test names no pick");
		}
	}
}
