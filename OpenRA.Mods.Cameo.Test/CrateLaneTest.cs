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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH L2-C / master plan M2-b (CRATE_PROOF_01 5be41204, DELTA_01 Q3-Q8; plan 29e98fed): the Crate lane is strict.
	[TestFixture]
	public class CrateLaneTest
	{
		const string File_ = "mods/Cameo/Traits/BotModules/CratePickupBotModule.cs";

		static string Source(string file) => System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !System.IO.File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return System.IO.File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		// Q1: exactly four order sites; QueueCrateMove has two callers, each after the claim of its own lease in the same method.
		[Test]
		public void Q1_EveryOrderSiteFollowsAClaimOfItsOwnLease()
		{
			var crate = Source(File_);
			Assert.That(Count(crate, "bot.QueueOrder("), Is.EqualTo(4), "K1/K2 inside QueueCrateMove (2), K3 hunter, K4 escort");
			Assert.That(Count(crate, "QueueCrateMove(bot, "), Is.EqualTo(2), "two callers of the waypoint helper (the call sites; the declaration has no `bot, ` prefix match)");

			foreach (var caller in new[] { "QueueCrateMove(bot, crateCollector, target, route);", "QueueCrateMove(bot, collector, target, route);" })
			{
				var order = crate.IndexOf(caller, StringComparison.Ordinal);
				Assert.That(order, Is.GreaterThan(0), caller);
				var claim = crate.LastIndexOf("BotUnitLeases.TryClaim(leases, ", order, StringComparison.Ordinal);
				Assert.That(claim, Is.GreaterThan(0), "a claim above " + caller);
				Assert.That(order - claim, Is.LessThan(700), "the claim sits just above " + caller);
				Assert.That(crate.Substring(claim, order - claim), Does.Contain("LeaseTicks(Info.ReservationTimeoutTicks)"));
			}
		}

		// Q2: the spare-hunter Move is the body of its own TryClaim.
		[Test]
		public void Q2_TheHunterMoveIsInsideItsClaim()
		{
			var crate = Source(File_);
			Assert.That(crate, Does.Contain("if (BotUnitLeases.TryClaim(leases, units[ui], LeaseOwner, BotLeasePurpose.Crate, LeaseTicks(Info.ReservationTimeoutTicks)))\n\t\t\t\t\t{\n\t\t\t\t\t\tNoteCrateOrdered(units[ui]);\n\t\t\t\t\t\tbot.QueueOrder(new Order(\"Move\", units[ui], Target.FromCell(world, cells[ti]), false));"));
		}

		// Q3: EscortMcv orders only after a successful claim and never ends the lease of a unit it orders (it expires).
		[Test]
		public void Q3_TheEscortOrderFollowsItsClaimAndNoReleaseCancelsIt()
		{
			var crate = Source(File_);
			var start = crate.IndexOf("void EscortMcv(", StringComparison.Ordinal);
			var order = crate.IndexOf("bot.QueueOrder(new Order(\"Move\", unit, Target.FromCell(world, mcv.Location), false));", start, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			Assert.That(order, Is.GreaterThan(start));
			var needs = crate.IndexOf("if (CrateReserveCA.NeedsEscortOrder(", start, StringComparison.Ordinal);
			var claim = crate.IndexOf("if (BotUnitLeases.TryClaim(leases, unit, LeaseOwner, BotLeasePurpose.Crate, EscortLeaseTicks(Info.ScanForCratesInterval, Info.HuntScanInterval)))", start, StringComparison.Ordinal);
			Assert.That(needs, Is.GreaterThan(start));
			Assert.That(claim, Is.GreaterThan(needs));
			Assert.That(order, Is.GreaterThan(claim), "the order is the body of the claim");
			var ordered = crate.Substring(needs, order - needs);
			Assert.That(ordered, Does.Not.Contain("EndExact"));
			Assert.That(ordered, Does.Not.Contain("EndHeld"));

			// A unit that needs no order is released, on the else branch only.
			Assert.That(crate, Does.Contain("else\n\t\t\t\t\tBotMissionLease.EndExact(leases, unit, LeaseOwner, BotLeasePurpose.Crate);"));
		}

		// Q4: every Crate lease length is positive and outlives the order drain; the helper never lets 0 or a negative reach TryClaim.
		// The drain: each tick the bot issues ceil(count / MinOrderQuotientPerTick) of the pending orders (ModularBot.DrainOrders), so a full MaxQueuedOrders queue empties in a geometric
		// number of ticks (24 at the defaults 512 / 5), not 512 / 5 = 102 (a linear reading would only fit a fixed batch). An order the ACTION BUDGET defers waits longer, but it is
		// re-gated at dispatch (a refused order is lost, never run for another owner), so the lease only has to cover the plain drain.
		[Test]
		public void Q4_EveryLeaseLengthIsPositiveAndOutlivesTheOrderDrain()
		{
			var bot = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			Assert.That(bot, Does.Contain("public readonly int MinOrderQuotientPerTick = 5;"));
			Assert.That(bot, Does.Contain("public readonly int MaxQueuedOrders = 512;"));
			Assert.That(bot, Does.Contain("var ordersToIssueThisTick = Math.Min(orders.Count / quotient + (orders.Count % quotient == 0 ? 0 : 1), orders.Count);"), "the per-tick batch is the ceiling of count / quotient");
			var drainBound = DrainTicks(512, 5);
			Assert.That(drainBound, Is.EqualTo(24));

			// K1-K3 (yaml carries no override: the code default).
			var crate = Source(File_);
			Assert.That(crate, Does.Contain("public readonly int ReservationTimeoutTicks = 1500;"));
			Assert.That(RepoFile("mods/cameo/ai/ai.yaml"), Does.Not.Contain("ReservationTimeoutTicks"), "no yaml override; add a case here if one appears");
			Assert.That(CratePickupBotModule.LeaseTicks(1500), Is.GreaterThan(drainBound));

			// A raw yaml value of 0 or -1 ("never released" for the reservation timer, "until released" for the registry) must not reach TryClaim.
			Assert.That(CratePickupBotModule.LeaseTicks(0), Is.EqualTo(CratePickupBotModule.DefaultLeaseTicks));
			Assert.That(CratePickupBotModule.LeaseTicks(-1), Is.EqualTo(CratePickupBotModule.DefaultLeaseTicks));
			Assert.That(CratePickupBotModule.LeaseTicks(250), Is.EqualTo(250));
			Assert.That(CratePickupBotModule.DefaultLeaseTicks, Is.GreaterThan(drainBound));
			Assert.That(Count(crate, "Math.Max(0, Info.ReservationTimeoutTicks)"), Is.Zero);

			// K4: two escort scan periods (defaults 50 and 50), always positive, above the drain at the default quotient 5 (24 ticks) and at 2, 3 and 8 (10, 15, 36 ticks).
			Assert.That(crate, Does.Contain("public readonly int ScanForCratesInterval = 50;"));
			Assert.That(crate, Does.Contain("public readonly int HuntScanInterval = 50;"));
			Assert.That(CratePickupBotModule.EscortLeaseTicks(50, 50), Is.EqualTo(100));
			Assert.That(CratePickupBotModule.EscortLeaseTicks(50, 50), Is.GreaterThan(drainBound));
			Assert.That(CratePickupBotModule.EscortLeaseTicks(80, 50), Is.EqualTo(100), "the shorter scan period");
			Assert.That(CratePickupBotModule.EscortLeaseTicks(0, 0), Is.EqualTo(2));
			Assert.That(CratePickupBotModule.EscortLeaseTicks(-5, 50), Is.EqualTo(2));
			foreach (var quotient in new[] { 2, 3, 5, 8 })
				Assert.That(CratePickupBotModule.EscortLeaseTicks(50, 50), Is.GreaterThan(DrainTicks(512, quotient)), "quotient " + quotient);
		}

		// Ticks for a queue of `count` to empty when each tick issues ceil(count / quotient) (ModularBot.DrainOrders, no budget deferral).
		static int DrainTicks(int count, int quotient)
		{
			var ticks = 0;
			while (count > 0)
			{
				count -= count / quotient + (count % quotient == 0 ? 0 : 1);
				ticks++;
			}

			return ticks;
		}

		// Q6: the lease rows of the switch registry never name the module; the lane is armed by the yaml list only.
		[Test]
		public void Q6_NoCratePickupBotModuleUnderTheLeaseRows()
		{
			var rows = RepoFile("tools/ai/increment_switches.yaml");
			foreach (var row in Regex.Split(rows, "\n(?=  [A-Za-z_][^\n]*:)"))
				if (row.Contains("BotUnitLeaseRegistry:"))
					Assert.That(row, Does.Not.Contain("CratePickupBotModule:"), row.Split('\n')[0]);
		}

		// Q7: the Normal-mode sweep runs only in Normal mode, visits only units this module ordered (no world scan), waits for the settle time, reads the lease before the release
		// and ends only this module's Crate leases of unrecorded units.
		[Test]
		public void Q7_TheNormalModeSweepReleasesOnlyOwnSettledUnrecordedCrateLeases()
		{
			var crate = Source(File_);
			Assert.That(crate, Does.Contain("if (mode == CrateMode.Normal)\n\t\t\t\tReleaseUnrecordedHunters(leases);"));
			var start = crate.IndexOf("void ReleaseUnrecordedHunters(", StringComparison.Ordinal);
			var end = crate.IndexOf("IEnumerable<Actor> EligibleUnits(", start, StringComparison.Ordinal);
			var body = crate.Substring(start, end - start);
			Assert.That(body, Does.Contain("foreach (var (collector, _) in reservations.Values)"));
			Assert.That(body, Does.Contain("foreach (var (collector, _) in cellReservations.Values)"));
			Assert.That(body, Does.Contain("foreach (var (unit, tick) in crateOrdered)"), "only units this module ordered");
			Assert.That(body, Does.Not.Contain("EligibleUnits"));
			Assert.That(body, Does.Not.Contain("ActorsHavingTrait"));
			Assert.That(body, Does.Not.Contain(".Where("));
			var settle = body.IndexOf("if (!SweepMayRelease(now, tick, settle))", StringComparison.Ordinal);
			var read = body.IndexOf("leases.LeaseOf(unit) is BotLease held && held.Owner == LeaseOwner && held.Purpose == BotLeasePurpose.Crate", StringComparison.Ordinal);
			var end2 = body.IndexOf("BotMissionLease.EndExact(leases, unit, LeaseOwner, BotLeasePurpose.Crate);", StringComparison.Ordinal);
			Assert.That(settle, Is.GreaterThan(0), "a unit ordered less than the settle time ago is skipped");
			Assert.That(read, Is.GreaterThan(settle));
			Assert.That(end2, Is.GreaterThan(read), "the lease is read first");
			Assert.That(body, Does.Contain("!recordedCollectors.Contains(unit)"));
			Assert.That(Count(body, "EndExact"), Is.EqualTo(1));

			// Every order site notes its unit: QueueCrateMove (K1, K2), the hunter (K3) and the escort (K4).
			Assert.That(Count(crate, "NoteCrateOrdered("), Is.EqualTo(4), "the helper and its three call sites");
			Assert.That(crate, Does.Contain("void QueueCrateMove(IBot bot, Actor collector, Target target, List<CPos> path)\n\t\t{\n\t\t\tNoteCrateOrdered(collector);"));
		}

		// Q9: the settle rule is a pure comparison; the settle time is the escort lease (two scan periods), above the plain drain.
		[Test]
		public void Q9_TheSweepWaitsForTheSettleTime()
		{
			var settle = CratePickupBotModule.EscortLeaseTicks(50, 50);
			Assert.That(CratePickupBotModule.SweepMayRelease(1000, 1000, settle), Is.False, "ordered this tick");
			Assert.That(CratePickupBotModule.SweepMayRelease(1000 + settle - 1, 1000, settle), Is.False);
			Assert.That(CratePickupBotModule.SweepMayRelease(1000 + settle, 1000, settle), Is.True);
			Assert.That(CratePickupBotModule.SweepMayRelease(5000, 1000, settle), Is.True);
		}

		// Q8: the yaml lists the module; the three lane pins are membership tests, so the list order does not matter.
		[Test]
		public void Q8_TheLaneIsListedInTheMigratedModules()
		{
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var m = Regex.Match(yaml, @"\n\t\tMigratedModules: ([^\n]*)\n");
			Assert.That(m.Success, Is.True);
			var list = m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries);
			Assert.That(list, Does.Contain("CratePickupBotModule"));
			Assert.That(list, Does.Contain("HarvesterBotModuleCA"));
			Assert.That(list, Does.Contain("ScoutBotModule"));
		}
	}
}
