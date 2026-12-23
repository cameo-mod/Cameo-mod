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
	// M2-c step 2, R2 (Orchestrator ruling 3e26a375): the genericbot profile is the strict lane. Its BotUnitLeaseRegistry
	// block must enforce at the order gate, migrate the four lane modules and carry the parting, stale-order, exact-release
	// and lifecycle switches. Classic has no registry block at all, so an absent registry is only legal on classic.
	// Pins the profile text only; the live-registry contention is in GarrisonLaneContentionTest.
	[TestFixture]
	public class GenericBotStrictProfilePinTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string RegistryBlock()
		{
			var yaml = Source("packaging/ai.yaml");
			var start = yaml.IndexOf("\n\tBotUnitLeaseRegistry:\n", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "the registry block exists in the genericbot profile");
			var end = yaml.IndexOf("\n\tBotLearnedPriors:\n", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "the registry block ends before the next module key");
			return yaml.Substring(start, end - start);
		}

		[Test]
		public void TheRegistryBlockIsWrittenOnceAndOnlyForGenericbot()
		{
			var yaml = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(yaml, @"(?m)^\tBotUnitLeaseRegistry:$").Count, Is.EqualTo(1),
				"one registry block: classic has none, so an absent registry is legal on classic only");
			Assert.That(RegistryBlock(), Does.Contain("\t\tRequiresCondition: genericbot\n"),
				"the registry is conditional on genericbot");
		}

		[Test]
		public void TheStrictLaneIsEnforcedAtTheOrderGate()
		{
			var block = RegistryBlock();
			Assert.That(block, Does.Contain("\t\tEnforceAtOrderGate: true\n"), "strict = the order gate refuses unleased orders");
			Assert.That(block, Does.Contain("\t\tMigratedModules: HarvesterBotModuleCA, EngineerBotModule, ScoutBotModule, CratePickupBotModule, GarrisonContestBotModule, LoadCargoBotModuleAS, LoadGarrisonerBotModuleCA\n"),
				"all seven migrated lane modules are enforced at the strict gate");
		}

		[Test]
		public void TheSwitchesThatTheStrictLaneNeedsAreArmed()
		{
			var block = RegistryBlock();
			foreach (var sw in new[] { "PartingOrderHelper", "StaleOrderGuard", "MissionCallers", "ExactReleases", "LeaseLifecycle", "LeaseGenerationTokens" })
				Assert.That(block, Does.Contain($"\t\t{sw}: true\n"), $"{sw} is armed in the genericbot profile");
		}

		[Test]
		public void TheSelfAbilityPassIsTheOnlyUnleasedOrderArmed()
		{
			var block = RegistryBlock();
			Assert.That(block, Does.Contain("\t\tSelfAbilityOrders: GrantTimedConditionOnDeploy, GrantConditionOnDeploy\n"),
				"the deploy ability passes the gate for a squad-held unit (timed order and deploy toggle, INFANTRY-DEPLOY-01 step 1, USER 2026-12-22); no other unleased order is armed here");
		}
	}
}
