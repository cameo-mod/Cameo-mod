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
			Assert.That(scout, Does.Contain("IBotUnitLeases leases = null)\n\t\t{\n\t\t\t// K1 (Fable M2-a review)"));
			Assert.That(scout.Split("BotUnitLeases.Of(player)").Length - 1, Is.EqualTo(1), "one read, in BotTick, before the squad-owned drop");
		}

		// P1 (L2-S-b, DELTA_01 S3): each order site follows a claim of its own lease in the same method.
		[Test]
		public void P1_EveryOrderSiteFollowsAClaimOfItsOwnLease()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			var heartbeat = scout.IndexOf("if (!leases.TryClaim(scout.Actor, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks))", StringComparison.Ordinal);
			var claim = scout.IndexOf("ClaimScouts(bot, leases);", StringComparison.Ordinal);
			var s1 = scout.IndexOf("bot.QueueOrder(new Order(\"Move\", actor, Target.FromCell(world, regions.CenterOf(region)), false));", StringComparison.Ordinal);
			Assert.That(heartbeat, Is.GreaterThan(0));
			Assert.That(claim, Is.GreaterThan(heartbeat), "the claim runs after the heartbeat renewal");
			Assert.That(s1, Is.GreaterThan(claim), "S1 sits after the heartbeat and the claim");

			var look = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.LookUnit.cs");
			var lookClaim = look.IndexOf("BotUnitLeases.TryClaim(leases, best, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks, out var token)", StringComparison.Ordinal);
			var s2 = look.IndexOf("bot.QueueOrder(new Order(\"Move\", best, Target.FromCell(world, cell), false));", StringComparison.Ordinal);
			Assert.That(lookClaim, Is.GreaterThan(0));
			Assert.That(s2, Is.GreaterThan(lookClaim), "S2 follows its own TryClaim");
			Assert.That(look.LastIndexOf("void UpdateLookUnit(", s2, StringComparison.Ordinal), Is.LessThan(lookClaim), "the claim and the order are in one method");
		}

		// P2 (L2-S-b): the scout list has one add site, and it follows the lease claim.
		[Test]
		public void P2_ScoutsAddHasOneSiteAndFollowsItsClaim()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(scout.Split("scouts.Add(").Length - 1, Is.EqualTo(1));
			var add = scout.IndexOf("scouts.Add(candidate);", StringComparison.Ordinal);
			var claim = scout.LastIndexOf("BotUnitLeases.TryClaim(leases, actor, LeaseOwner", add, StringComparison.Ordinal);
			Assert.That(claim, Is.GreaterThan(0), "the add follows a TryClaim in the same loop");
			Assert.That(add - claim, Is.LessThan(400), "the claim sits just above the add");
		}

		// P3 (L2-S-b): the idle pool is assigned in one place only.
		[Test]
		public void P3_IdlePoolIsAssignedOnlyInUpdatedIdleBaseUnits()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(scout.Split("idlePool = ").Length - 1, Is.EqualTo(1));
			var assign = scout.IndexOf("idlePool = unitsHangingAroundTheBase;", StringComparison.Ordinal);
			Assert.That(scout.LastIndexOf("UpdatedIdleBaseUnits(", assign, StringComparison.Ordinal), Is.GreaterThan(0), "the one assignment is in UpdatedIdleBaseUnits");
		}

		// P4 (L2-S-b, DELTA_01 P4): 3 * ScanInterval exceeds the worst-case order drain. The constants are checked against source text.
		[Test]
		public void P4_ScoutLeaseOutlivesTheOrderDrain()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(scout, Does.Contain("public readonly int ScanInterval = 50;"));
			Assert.That(scout, Does.Contain("int ScoutLeaseTicks => 3 * System.Math.Max(1, Info.ScanInterval);"));
			var bot = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			Assert.That(bot, Does.Contain("public readonly int MinOrderQuotientPerTick = 5;"));
			Assert.That(bot, Does.Contain("public readonly int MaxQueuedOrders = 512;"));
			const int drainBound = 512 / 5;
			Assert.That(3 * 50, Is.GreaterThan(drainBound), "3 * ScanInterval exceeds the drain bound");
		}

		// P6 (L2-S-b, DELTA_01 P6): no ScoutBotModule key inside any switch row that arms the lease registry.
		[Test]
		public void P6_NoScoutBotModuleUnderTheLeaseRows()
		{
			var rows = RepoFile("tools/ai/increment_switches.yaml");
			foreach (var row in System.Text.RegularExpressions.Regex.Split(rows, "\n(?=  [A-Za-z_][^\n]*:)"))
				if (row.Contains("BotUnitLeaseRegistry:"))
					Assert.That(row, Does.Not.Contain("ScoutBotModule:"), row.Split('\n')[0]);
		}

		// K1 (Fable M2-a review, delta): a hand-back with no idle pool still removes the scout from this module's lists.
		// Source pin on the body of ReturnScoutToIdlePool: no early return before the removal; the pool add is the only pool-gated step.
		[Test]
		public void K1_HandBackDropsTheScoutEvenWithoutAnIdlePool()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			var start = scout.IndexOf("static void ReturnScoutToIdlePool(", StringComparison.Ordinal);
			var end = scout.IndexOf("static bool IdlePoolContainsActor(", start, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			var body = scout.Substring(start, end - start);
			Assert.That(body, Does.Not.Contain("if (idlePool == null)"), "no early return before the scout leaves the lists");
			Assert.That(body.IndexOf("scouts.Remove(scout);", StringComparison.Ordinal), Is.GreaterThan(0));
			Assert.That(body, Does.Contain("if (idlePool != null && !IdlePoolContainsActor(idlePool, scout.Actor))"));
		}

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}
	}
}
