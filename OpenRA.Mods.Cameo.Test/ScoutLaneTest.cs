#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH L2-S (row scout_lane; SCOUT_PROOF_01 5ecc7574, DELTA_01 S1/S3/S4; PATCH_TEXT_01 L2-S-a, L2-S-b).
	[TestFixture]
	public class ScoutLaneTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		// P7 (L2-S-a): a hand-back ends the scout's own lease at the two sites that hand a unit over, and nowhere else.
		[Test]
		public void P7_EndHeldOnlyAtTheSquadDropAndTheIdlePoolReturn()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			const string release = "BotMissionLease.EndHeld(leases, scout.Actor, LeaseOwner)";
			var count = 0;
			for (var i = scout.IndexOf(release, StringComparison.Ordinal); i >= 0; i = scout.IndexOf(release, i + 1, StringComparison.Ordinal))
				count++;

			Assert.That(count, Is.EqualTo(2), "the squad-owned drop and ReturnScoutToIdlePool, nothing else");
		}

		// P7 (L2-S-a, S4): the service is read once in BotTick and passed down; the helpers keep their old call shape through a trailing default.
		[Test]
		public void P7_ServiceIsPassedNotReReadPerCandidate()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(scout, Does.Contain("void ClaimScouts(IBot bot, IBotUnitLeases leases)"));
			Assert.That(scout, Does.Contain("BotUnitLeases.TryClaim(leases, actor, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks)"));
			Assert.That(scout, Does.Contain("List<UnitWposWrapper> idlePool, IBotUnitLeases leases = null)"));
			Assert.That(scout, Does.Contain("IBotUnitLeases leases = null)\n\t\t{\n\t\t\tif (idlePool == null)"));
			Assert.That(scout.Split("BotUnitLeases.Of(player)").Length - 1, Is.EqualTo(1), "one read, in BotTick, before the squad-owned drop");
		}
	}
}
