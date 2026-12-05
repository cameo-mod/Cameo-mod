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
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-03 P8 (b), row mcv_lease_stall_release (CONSOLIDATE_03_P8_DESIGN_01.md): a live MCV that has not changed cell for McvLeaseStallTicks gives its field lease up and
	// the field is parked; no order is issued. Default off in code, on in @generic.
	[TestFixture]
	public sealed class McvLeaseStallTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheRowIsDefaultOffRegisteredAndOnInGeneric()
		{
			Assert.That(AblationIds.McvLeaseStallRelease, Is.EqualTo("mcv_lease_stall_release"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.McvLeaseStallRelease));

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool McvLeaseStallRelease = false;"), "default off in code");
			Assert.That(planner, Does.Contain("public readonly int McvLeaseStallTicks = 1500;"));
			Assert.That(planner, Does.Contain("bool McvLeaseStallOn => Info.McvLeaseStallRelease && Info.FieldCoverage && !ablateMcvLeaseStall.Off(player, AblationIds.McvLeaseStallRelease);"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, "\t\tMcvLeaseStallRelease: true\n").Count, Is.EqualTo(1), "the genericbot expansion block only");
			Assert.That(yaml, Does.Contain("\t\tMcvLeaseStallTicks: 1500\n"));
		}

		[Test]
		public void TheStallReleasesTheLeaseParksTheFieldAndIssuesNoOrder()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			// The holder-gone sweep is the foreach that contains the `transformedIntoYard || SiteHolderGone(` check, not the first foreach over
			// mcvLeases.Ids() in the file (SiteHolderGone is also declared further up, so the call text is the anchor).
			var goneCheck = "transformedIntoYard || SiteHolderGone(";
			var goneAt = planner.IndexOf(goneCheck, StringComparison.Ordinal);
			Assert.That(goneAt, Is.GreaterThanOrEqualTo(0), "the sweep's holder-gone check exists");
			var sweepStart = planner.LastIndexOf("foreach (var id in mcvLeases.Ids())", goneAt, StringComparison.Ordinal);
			Assert.That(sweepStart, Is.GreaterThanOrEqualTo(0));
			var sweep = planner.Substring(sweepStart);
			sweep = sweep.Substring(0, sweep.IndexOf("var diagonalCells = ", StringComparison.Ordinal));
			Assert.That(sweep.Length, Is.LessThan(5000), "a tight slice around the one sweep loop");

			var gone = sweep.IndexOf(goneCheck, StringComparison.Ordinal);
			var stall = sweep.IndexOf("else if (McvLeaseStallOn)", StringComparison.Ordinal);
			Assert.That(gone, Is.GreaterThanOrEqualTo(0));
			Assert.That(stall, Is.GreaterThan(gone), "a gone holder is released first; the stall test only runs for a live MCV");
			Assert.That(sweep, Does.Contain("mcvLeases.Note(id, heading.Location, leaseNow);"));
			Assert.That(sweep, Does.Contain("mcvLeases.Stalled(id, leaseNow, Info.McvLeaseStallTicks)"));
			Assert.That(sweep, Does.Contain("parkedUntil[stalledField] = leaseNow + Info.ParkTicks;"));

			// The holder-gone branch has its own Release, so the stall branch must be checked on its own: removing the Release from the
			// stall block (the lease would then never end and the field stay claimed) must fail this test.
			var goneBlock = sweep.Substring(gone, stall - gone);
			var stallBlock = sweep.Substring(stall);
			// Every release goes through ReleaseMcvLease (EXPAND-FIX-01 F3): the lease and the team claim published with it end in the same step.
			Assert.That(goneBlock, Does.Contain("ReleaseMcvLease(id);"), "the holder-gone branch releases");
			var stallRelease = stallBlock.IndexOf("ReleaseMcvLease(id);", StringComparison.Ordinal);
			Assert.That(stallRelease, Is.GreaterThanOrEqualTo(0), "the stall branch releases the lease itself");
			Assert.That(stallBlock.IndexOf("parkedUntil[stalledField] = leaseNow + Info.ParkTicks;", StringComparison.Ordinal), Is.GreaterThan(stallRelease),
				"release first, then park the field");
			// ReleaseMcvLease (ExpandFix) is the one release helper the sweep uses; it must still end the book's lease.
			var expandFix = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs");
			var helperAt = expandFix.IndexOf("void ReleaseMcvLease(uint actorId)", StringComparison.Ordinal);
			Assert.That(helperAt, Is.GreaterThanOrEqualTo(0));
			Assert.That(expandFix.Substring(helperAt, 600), Does.Contain("mcvLeases.Release(actorId);"), "the helper ends the lease in the book");
			Assert.That(sweep, Does.Not.Contain("QueueOrder"), "no order: the engine MCV manager stays the only owner");
			Assert.That(sweep, Does.Not.Contain("new Order("));
		}
	}
}
