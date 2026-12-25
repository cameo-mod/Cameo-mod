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
	public sealed class BotExactReleaseSitesTest02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		// Every spelling of the legacy call the inventory found: `leases?.Release(x, LeaseOwner)`, `BotUnitLeases.Of(player)?.Release(...)`, `registry?.Release(...)`, `leases.Release(...)`.
		static readonly Regex LegacyRelease = new(@"\.Release\([^()]*(\([^()]*\))?[^()]*,\s*LeaseOwner\)", RegexOptions.Compiled);

		// R2: the Cameo mission modules. EndHeld = the module claims with more than one purpose.
		[TestCase("mods/Cameo/Traits/BotModules/EngineerBotModule.cs", "BotMissionLease.EndHeld(leases, ", ", LeaseOwner);", 7)] // with LaunchSneak (ENG-SNEAK-02); the parting order ends its lease in BotMissionLease.OrderThenPart (pinned in EngineerPartingLeaseTest)
		[TestCase("mods/Cameo/Traits/BotModules/CratePickupBotModule.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Crate);", 6)]
		[TestCase("mods/Cameo/Traits/BotModules/UnitRepairBotModule.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Repair);", 2)]
		[TestCase("mods/Cameo/Traits/BotModules/BridgeRepairBotModule.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Repair);", 2)]
		[TestCase("mods/Cameo/Traits/BotModules/DeployBotModule.cs", "BotMissionLease.EndExact(registry, ", ", LeaseOwner, BotLeasePurpose.Mission);", 1)]
		// R3: the garrison and cargo modules. Three modules share the purpose Garrison; the owner name tells their leases apart.
		[TestCase("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Garrison);", 3)]
		[TestCase("mods/Cameo/Traits/BotModules/GarrisonDefenseBotModule.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Garrison);", 2)]
		[TestCase("mods/Cameo/Traits/BotModules/LoadCargoBotModuleAS.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Mission);", 3)]
		[TestCase("mods/CA/Traits/BotModules/LoadGarrisonerBotModuleCA.cs", "BotMissionLease.EndExact(leases, ", ", LeaseOwner, BotLeasePurpose.Garrison);", 3)]
		public void TheModuleEndsItsLeasesThroughTheExactSeam(string file, string head, string tail, int sites)
		{
			var text = Source(file);
			Assert.That(LegacyRelease.Matches(text).Count, Is.Zero, "no owner-only release left in " + file);
			Assert.That(Count(text, head), Is.EqualTo(sites), "every release site of " + file + " calls the seam");
			Assert.That(Regex.Matches(text, Regex.Escape(head) + @"\w+(\.\w+)*" + Regex.Escape(tail)).Count, Is.EqualTo(sites), "each with the purpose the module claims with");
		}

		[Test]
		public void ContestUsesOneSharedPartingAndClaimPath()
		{
			var text = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(Count(text, "BotMissionLease.OrderThenRelease("), Is.EqualTo(1));
			Assert.That(Count(text, "bot.QueueOrder(stop);"), Is.EqualTo(1));
			foreach (var verb in new[] { "AttackMove", "EnterGarrison" })
				Assert.That(Count(text, "bot.QueueOrder(new Order(\"" + verb + "\","), Is.EqualTo(1), verb);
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
		public void NoGarrisonContestPartialFileReleasesOutsideTheSeam()
		{
			// GARRISON-ALL split the module over partial files; a release added to any of them must use the seam too.
			var dir = Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules");
			var files = Directory.GetFiles(dir, "GarrisonContestBotModule*.cs");
			Assert.That(files.Length, Is.GreaterThan(1), "the partial files are in the test's source copy");
			foreach (var f in files)
				Assert.That(LegacyRelease.Matches(File.ReadAllText(f)).Count, Is.Zero, Path.GetFileName(f));
		}

		[Test]
		public void TheSquadDoorEndsWhatTheSquadManagerHolds()
		{
			// R4. The squad door delegate (this row). S1 moved the squad manager's five own release sites to BotMissionLease.EndOwned (BotSquadEndHeldTest pins them); StalemateLeasePlanCA keeps the one BotMissionLease.End for the Squad purpose.
			var squad = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(squad, Does.Contain("static void SquadDoorRelease(IBotUnitLeases leases, Actor actor) => BotMissionLease.EndHeld(leases, actor, LeaseOwner);"));
			Assert.That(squad, Does.Contain("SquadDoorRegistry, SquadDoorClaim, SquadDoorRelease, SquadDoorBegin"), "the delegate keeps its name and place");
			Assert.That(LegacyRelease.Matches(squad).Count, Is.Zero, "no owner-only release left in the squad manager");

			// Why EndHeld: the squad manager is an emergency module, and the order gate takes a unit over in its name for the purpose Emergency.
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs"), Does.Contain("public readonly HashSet<string> EmergencyModules = [\"SquadManagerBotModuleCA\"];"));
			Assert.That(Source("mods/Cameo/Traits/ModularBot.cs"), Does.Contain("registry.CommitPreemptions(preempts, BotIssuer.TypeOf(plan.Issuer), BotLeasePurpose.Emergency, registry.Info.EmergencyLeaseTicks, out var afterDispatch)"));
		}

		[Test]
		public void TheFransTransportEndsItsMissionLeasesThroughTheSeam()
		{
			// R5. Transport and passengers are all held for Mission (TryClaim, or the handoff from the engineer). On master this module runs on the donor type fransbot only,
			// which has no lease registry (every call is a no-op there); under the increment arm E_engt_transport it runs on generic bots and the releases go by token.
			var text = Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs");
			Assert.That(LegacyRelease.Matches(text).Count, Is.Zero, "no owner-only release left");
			// ENGINEER-HANDOFF-CRAFT-01: 6 -> 7, the kept craft of a hand-off note is released through the same seam (HandoffCraftEnd).
			Assert.That(Count(text, "BotMissionLease.EndExact("), Is.EqualTo(7));
			Assert.That(Regex.Matches(text, @"BotMissionLease\.EndExact\((leases|legLeases|BotUnitLeases\.Of\(player\)), \w+(\.\w+)*, LeaseOwner, BotLeasePurpose\.Mission\);").Count, Is.EqualTo(7));
			Assert.That(Regex.Matches(text, @"LeaseOwner,\s*BotLeasePurpose\.(?!Mission\b)").Count, Is.Zero, "the module claims and releases with one purpose");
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
