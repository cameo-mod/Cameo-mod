#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH slices R2-R5 (row lease_exact_releases; design CONSOLIDATE_FINISH_01_DESIGN_02 525eef96): the modules end their leases through
	// BotMissionLease.EndExact / EndHeld, with the purpose they claim with; no owner-only Release call is left in a migrated file. Source pins, one case per file.
	[TestFixture]
	public sealed class BotExactReleaseSitesTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		// Every spelling of the legacy call the inventory found: `leases?.Release(x, LeaseOwner)`, `BotUnitLeases.Of(player)?.Release(...)`, `registry?.Release(...)`, `leases.Release(...)`.
		static readonly Regex LegacyRelease = new(@"\.Release\([^()]*(\([^()]*\))?[^()]*,\s*LeaseOwner\)", RegexOptions.Compiled);

		// R2: the Cameo mission modules. EndHeld = the module claims with more than one purpose.
		[TestCase("mods/Cameo/Traits/BotModules/EngineerBotModule.cs", "BotMissionLease.EndHeld(leases, ", ", LeaseOwner);", 5)]
		[TestCase("mods/Cameo/Traits/BotModules/CratePickupBotModule.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Crate);", 4)]
		[TestCase("mods/Cameo/Traits/BotModules/UnitRepairBotModule.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Repair);", 2)]
		[TestCase("mods/Cameo/Traits/BotModules/BridgeRepairBotModule.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Repair);", 2)]
		[TestCase("mods/Cameo/Traits/BotModules/DeployBotModule.cs", "BotMissionLease.EndExact(registry, ", ", LeaseOwner, BotLeasePurpose.Mission);", 1)]
		public void TheModuleEndsItsLeasesThroughTheExactSeam(string file, string head, string tail, int sites)
		{
			var text = Source(file);
			Assert.That(LegacyRelease.Matches(text).Count, Is.Zero, "no owner-only release left in " + file);
			Assert.That(Count(text, head), Is.EqualTo(sites), "every release site of " + file + " calls the seam");
			Assert.That(Regex.Matches(text, Regex.Escape(head) + @"\w+(\.\w+)*" + Regex.Escape(tail)).Count, Is.EqualTo(sites), "each with the purpose the module claims with");
		}

		[Test]
		public void TheEngineerNeverNamesAPurposeAtARelease()
		{
			// It claims Capture at four sites and PurposeOf(job) (Capture or Engineer) at two, so a fixed purpose at a release could miss: it releases what it holds.
			var text = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			Assert.That(text, Does.Not.Contain("BotMissionLease.EndExact("));
			Assert.That(text, Does.Contain("BotUnitLeases.TryClaim(leases, engineer, LeaseOwner, PurposeOf(job), Info.LeaseTicks)"));
		}

		[Test]
		public void TheLegacyPatternCatchesEverySpelling()
		{
			foreach (var legacy in new[]
			{
				"leases?.Release(a, LeaseOwner);", "leases.Release(u.Actor, LeaseOwner);", "BotUnitLeases.Of(player)?.Release(passenger, LeaseOwner);",
				"registry?.Release(unit, LeaseOwner);", "legLeases?.Release(leg.Passenger, LeaseOwner);",
			})
				Assert.That(LegacyRelease.IsMatch(legacy), Is.True, legacy);

			foreach (var exact in new[]
			{
				"BotMissionLease.EndHeld(leases, a, LeaseOwner);", "BotMissionLease.EndExact(leases, a, LeaseOwner, BotLeasePurpose.Crate);",
				"ExpansionMcvLease.Release(leases, mcv, demand.LeaseToken);", "leases.Release(actor, owner, held.Token);",
			})
				Assert.That(LegacyRelease.IsMatch(exact), Is.False, exact);
		}
	}
}
