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

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UBA-SPEC-01 L3-E: with the switch engineer_parting_lease on, a parting order (stuck, pullback, superseded) is queued first
	/// and the owner's lease is renewed to PartingLeaseTicks (fix A), instead of being released at once; a refused renewal in
	/// Housekeep drops the dead job and a refused claim in Recheck issues no reroute (fix B). Off = the statements as before.
	/// Static source pins only.
	/// </summary>
	[TestFixture]
	public class EngineerPartingLeaseTest
	{
		const string Module = "OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndTheLengthIsAboveTheDrainBound()
		{
			var source = RepoFile(Module);
			Assert.That(source, Does.Contain("public readonly bool PartingLease = false;"));
			Assert.That(source, Does.Contain("public readonly int PartingLeaseTicks = 25;"), "above the order drain bound (24)");
			Assert.That(source, Does.Contain("bool PartingLeaseOn => Info.PartingLease;"));
		}

		[Test]
		public void TheSwitchIsArmedInTheEngineerBlockAndHasItsRows()
		{
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var block = yaml.IndexOf("\n\tEngineerBotModule:\n", StringComparison.Ordinal);
			Assert.That(block, Is.GreaterThan(0));
			Assert.That(yaml.IndexOf("\t\tPartingLease: true\n", block, StringComparison.Ordinal), Is.GreaterThan(block), "armed in the EngineerBotModule block");

			var rows = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(rows, Does.Contain("  engineer_parting_lease: restraint"), "class row");
			Assert.That(rows, Does.Contain("  engineer_parting_lease:"), "group row");
			Assert.That(rows, Does.Contain("    EngineerBotModule:\n      PartingLease: true\n"));
		}

		[Test]
		public void PartOrderQueuesTheOrderBeforeTheRenewal()
		{
			var source = RepoFile(Module);
			Assert.That(source, Does.Contain("BotMissionLease.OrderThenPart(bot.QueueOrder, leases, a, LeaseOwner, order, purpose, Info.PartingLeaseTicks);"));

			var helperSource = RepoFile("OpenRA.Mods.CA/Traits/BotModules/BotMissionLease.cs");
			var helper = helperSource.IndexOf("public static void OrderThenPart(", StringComparison.Ordinal);
			Assert.That(helper, Is.GreaterThan(0));
			var queue = helperSource.IndexOf("queue(order);", helper, StringComparison.Ordinal);
			var renew = helperSource.IndexOf("BotUnitLeases.TryClaim(leases, actor, owner, purpose, ticks)", helper, StringComparison.Ordinal);
			Assert.That(queue, Is.GreaterThan(helper));
			Assert.That(renew, Is.GreaterThan(queue), "the shared helper queues first, then renews the lease");
		}

		[Test]
		public void TheThreePartingSitesUseTheOrderThenRenewalHelper()
		{
			var source = RepoFile(Module);
			var stops = Regex.Matches(source, Regex.Escape("PartOrder(bot, leases, a, new Order(\"Stop\", a, false), PurposeOf(job.Job));")).Count;
			Assert.That(stops, Is.EqualTo(2), "the stuck and the superseded Stop");

			// The pullback Move lives in PartCaptureHome. Recheck lets only a Capture job through, so the fixed purpose equals PurposeOf(job.Job).
			var from = source.IndexOf("void PartCaptureHome(IBot bot, IBotUnitLeases leases, Actor mover)", StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			var home = source[from..source.IndexOf("\n\t\t}\n", from, StringComparison.Ordinal)];
			Assert.That(home, Does.Contain("var move = new Order(\"Move\", mover, Target.FromCell(world, initialBaseCenter), false);\n\t\t\tif (PartingLeaseOn)\n\t\t\t\tPartOrder(bot, leases, mover, move, BotLeasePurpose.Capture);"), "the pullback Move");
			Assert.That(source, Does.Contain("assigned.Remove(a);\n\t\t\tPartCaptureHome(bot, leases, a);\n\t\t\tEndMission(a, job, EngineerCheck.Working, true);"), "the pullback uses it");
			Assert.That(source, Does.Contain("if (target == null || job.Job != EngineerJob.Capture || "), "capture jobs only");
			Assert.That(source, Does.Contain("static BotLeasePurpose PurposeOf(EngineerJob job) => job == EngineerJob.Capture ? BotLeasePurpose.Capture : BotLeasePurpose.Engineer;"));
		}

		[Test]
		public void TheSiteBranchKeepsTheOldStatementsWhenTheSwitchIsOff()
		{
			var source = RepoFile(Module);
			// Every helper site sits in an if (PartingLeaseOn) ... else if (PartingHelperOn) chain; the inline release is still the last else.
			Assert.That(Regex.Matches(source, Regex.Escape("else if (BotMissionLease.PartingHelperOn(leases))")).Count, Is.EqualTo(3));
			Assert.That(source, Does.Contain("bot.QueueOrder(new Order(\"Stop\", a, false));\n"), "the classic Stop line is unchanged");
		}

		[Test]
		public void AHeldJobWhoseRenewalIsRefusedIsDroppedWithoutAnOrder()
		{
			var source = RepoFile(Module);
			var gate = source.IndexOf("&& PartingLeaseOn)", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0), "fix B is gated by the switch");
			var drop = source.IndexOf("assigned.Remove(a);", gate, StringComparison.Ordinal);
			var endMission = source.IndexOf("EndMission(a, job, EngineerCheck.Working);", gate, StringComparison.Ordinal);
			var breakAt = source.IndexOf("break;", gate, StringComparison.Ordinal);
			Assert.That(drop, Is.GreaterThan(gate));
			Assert.That(endMission, Is.GreaterThan(drop));
			Assert.That(breakAt, Is.GreaterThan(endMission), "the dropped job leaves the switch section without going on to the sample update");
			Assert.That(source.Substring(gate, breakAt - gate), Does.Not.Contain("QueueOrder"), "a refused renewal issues no order");
			Assert.That(source.Substring(gate, breakAt - gate), Does.Not.Contain("EndHeld"), "and releases nothing");
		}

		[Test]
		public void ARefusedRecheckClaimIssuesNoReroute()
		{
			var source = RepoFile(Module);
			var claim = source.IndexOf("if (PartingLeaseOn && !BotUnitLeases.TryClaim(leases, a, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks))", StringComparison.Ordinal);
			var waypoints = source.IndexOf("var waypoints = Waypoints(fresh, Info.RouteWaypointSpacing, Info.ApproachCells, target.Location);", StringComparison.Ordinal);
			Assert.That(claim, Is.GreaterThan(0));
			Assert.That(waypoints, Is.GreaterThan(claim), "the claim is made before the reroute orders");
			Assert.That(source.Substring(claim, waypoints - claim), Does.Contain("return false;"));
		}

		[Test]
		public void TheEngineerIsAMigratedLaneWithItsSwitchArmed()
		{
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var engineerLanes = System.Text.RegularExpressions.Regex.Match(yaml, @"\n\t\tMigratedModules: ([^\n]*)\n");
			Assert.That(engineerLanes.Groups[1].Value.Split(',', System.StringSplitOptions.TrimEntries), Does.Contain("EngineerBotModule"), "the Engineer lane is strict, so its switch must be armed with it");
		}

		[Test]
		public void TheTransportDeliveryClaimsBeforeTheCaptureOrder()
		{
			var source = RepoFile(Module);
			var claim = source.IndexOf("if (PartingLeaseOn && !BotUnitLeases.TryClaim(leases, a, LeaseOwner, BotLeasePurpose.Capture, Info.LeaseTicks))", StringComparison.Ordinal);
			var order = source.IndexOf("bot.QueueOrder(new Order(\"CaptureActor\", a, Target.FromActor(t), true));", StringComparison.Ordinal);
			Assert.That(claim, Is.GreaterThan(0), "E3: the claim is switch-gated");
			Assert.That(order, Is.GreaterThan(claim), "E3: the claim comes before the capture order");
		}

		[Test]
		public void TheMigrationAndItsSwitchAreReadTogether()
		{
			// The lane is strict (MigratedModules, the BotUnitLeaseRegistry block) and its switch is armed in the EngineerBotModule block:
			// one pin reads both blocks, so ablating the switch alone while the lane is migrated cannot pass.
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var migrated = System.Text.RegularExpressions.Regex.Match(yaml, @"\n\t\tMigratedModules: ([^\n]*)\n");
			Assert.That(migrated.Success, Is.True, "the registry has a MigratedModules line");
			Assert.That(migrated.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries), Does.Contain("EngineerBotModule"));

			var engineer = System.Text.RegularExpressions.Regex.Match(yaml, @"\n\tEngineerBotModule:\n((?:\t\t.*\n)*)");
			Assert.That(engineer.Success, Is.True, "the EngineerBotModule block exists");
			Assert.That(engineer.Groups[1].Value, Does.Contain("\t\tPartingLease: true\n"), "the switch is armed in that block");

			var rows = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(rows, Does.Contain("Cannot be ablated alone while EngineerBotModule is in MigratedModules"), "the row says the two ablate together");
		}

		[Test]
		public void TheDrainBoundThatTheLengthDependsOnIsPinned()
		{
			// PartingLeaseTicks (25) is above the worst-case drain of a full queue: 24 ticks at quotient 5 (ModularBot.cs:42, :56, :770).
			// A change to any of the three constants must come with a new length.
			var bot = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			Assert.That(bot, Does.Contain("public readonly int MinOrderQuotientPerTick = 5;"));
			Assert.That(bot, Does.Contain("public readonly int MaxQueuedOrders = 512;"));
			Assert.That(bot, Does.Contain("var ordersToIssueThisTick = Math.Min(orders.Count / quotient + (orders.Count % quotient == 0 ? 0 : 1), orders.Count);"));
		}
	}
}
