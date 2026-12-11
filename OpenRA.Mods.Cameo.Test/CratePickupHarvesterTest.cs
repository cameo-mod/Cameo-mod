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
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UBA-HARV-01: a harvester-trait unit is never a crate runner or an escort (the shared EligibleUnits rule), behind the
	/// per-bot switch ExcludeHarvesters (off in code, armed for generic bots in ai.yaml). Another owner's lease always refuses.
	/// A harvester that already holds our own Crate lease when the switch turns on is released exactly and not recalled.
	/// </summary>
	[TestFixture]
	public class CratePickupHarvesterTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		[TestCase(true, true, false, false, TestName = "switch on: an unleased harvester is refused")]
		[TestCase(true, false, false, true, TestName = "switch on: a non-harvester unleased unit stays eligible")]
		[TestCase(false, true, false, true, TestName = "switch off: a harvester is admitted as before")]
		[TestCase(true, true, true, false, TestName = "another owner's lease refuses in every case")]
		[TestCase(false, false, true, false, TestName = "another owner's lease refuses with the switch off too")]
		public void TheSharedRuleTruthTable(bool excludeHarvesters, bool isHarvester, bool claimedByOther, bool expected)
		{
			Assert.That(CratePickupBotModule.UnitAdmitted(excludeHarvesters, isHarvester, claimedByOther), Is.EqualTo(expected));
		}

		[Test]
		public void NoRegistryGivesTheOldRuleMinusHarvesters()
		{
			// No lease registry (classic): no claim is known, so only the harvester rule can refuse.
			Assert.That(CratePickupBotModule.UnitAdmitted(true, false, false), Is.True, "a non-harvester is admitted as before");
			Assert.That(CratePickupBotModule.UnitAdmitted(true, true, false), Is.False, "a harvester is refused with no registry at all");
			Assert.That(CratePickupBotModule.UnitAdmitted(false, true, false), Is.True, "switch off with no registry = the old rule");
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedOnlyForGenericInYaml()
		{
			var crate = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/CratePickupBotModule.cs");
			Assert.That(crate, Does.Contain("public readonly bool ExcludeHarvesters = false;"));
			Assert.That(crate, Does.Contain("bool ExcludeHarvestersOn => Info.ExcludeHarvesters && switchesActive;"), "the switch is live only with the bot's switches active (classic keeps the old rule)");
			Assert.That(crate, Does.Contain("UnitAdmitted(ExcludeHarvestersOn, a.Info.HasTraitInfo<HarvesterInfo>(), BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))"), "the hunt and the escort share one rule");

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var block = yaml.IndexOf("\tCratePickupBotModule:\n", StringComparison.Ordinal);
			Assert.That(block, Is.GreaterThan(0));
			Assert.That(yaml.IndexOf("\t\tExcludeHarvesters: true\n", block, StringComparison.Ordinal), Is.GreaterThan(block), "armed in the generic CratePickupBotModule block");
		}

		[Test]
		public void AHarvesterHoldingOurCrateLeaseIsReleasedExactlyAndNotRecalled()
		{
			var crate = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/CratePickupBotModule.cs");
			var escort = crate.IndexOf("void EscortMcv(", StringComparison.Ordinal);
			Assert.That(escort, Is.GreaterThan(0));

			var harvesterRelease = crate.IndexOf("BotMissionLease.EndExact(leases, h, LeaseOwner, BotLeasePurpose.Crate);", escort, StringComparison.Ordinal);
			var recall = crate.IndexOf("bot.QueueOrder(new Order(\"Move\", unit, Target.FromCell(world, mcv.Location), false));", escort, StringComparison.Ordinal);
			Assert.That(harvesterRelease, Is.GreaterThan(escort), "the harvester's own crate lease is released in the escort");
			Assert.That(recall, Is.GreaterThan(harvesterRelease), "the recall loop for the other units comes after, unchanged");

			// The harvester loop issues no order: its text carries no QueueOrder between the foreach and the release.
			var loopStart = crate.IndexOf("if (ExcludeHarvestersOn)", escort, StringComparison.Ordinal);
			var loopText = crate.Substring(loopStart, harvesterRelease - loopStart);
			Assert.That(loopText, Does.Not.Contain("QueueOrder"), "a harvester is never recalled");
			Assert.That(loopText, Does.Contain("!BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner)"), "another owner's lease is never touched");
		}

		[Test]
		public void TheIncrementRowAndRestraintPinAreInPlace()
		{
			var rows = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(rows, Does.Contain("  uba_harv_crate_exclude: restraint"));
			Assert.That(rows, Does.Contain("    CratePickupBotModule:\n      ExcludeHarvesters: true\n"));
		}
	}
}
