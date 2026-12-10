#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is made available under the GNU General Public License
 * version 3 or any later version. See COPYING for details.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH L1 (CONSOLIDATE_FINISH_L1_INTERLOCK_DESIGN_01 + DELTA_01): a migrated lane always claims. The DEV ablation row of a module
	// must not be able to switch its claim off once the order gate is strict for that module, or the gate refuses every order of the lane.
	[TestFixture]
	public sealed class LaneClaimTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[TestCase(false, false, false, false)]
		[TestCase(false, true, false, false)]
		[TestCase(true, false, false, true)]
		[TestCase(true, true, false, false)]
		[TestCase(false, false, true, true)]
		[TestCase(false, true, true, true)]
		[TestCase(true, false, true, true)]
		[TestCase(true, true, true, true)]
		public void MustClaimIsTheSwitchWithItsRowUnlessTheLaneIsMigrated(bool switchOn, bool rowAblated, bool laneMigrated, bool expected)
		{
			Assert.That(LaneClaim.MustClaim(switchOn, rowAblated, laneMigrated), Is.EqualTo(expected));
		}

		// An implementer of the old members only: the new member is inherited.
		sealed class OldShape : IBotUnitLeases
		{
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public void Release(Actor actor, string owner) { }
			public bool IsClaimedByOther(Actor actor, string owner) => false;
			public BotLease? LeaseOf(Actor actor) => null;
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => true;
		}

		sealed class Migrated : IBotUnitLeases
		{
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public void Release(Actor actor, string owner) { }
			public bool IsClaimedByOther(Actor actor, string owner) => false;
			public BotLease? LeaseOf(Actor actor) => null;
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => true;
			public bool IsMigratedLane(string issuer) => issuer == "HarvesterBotModuleCA";
		}

		[Test]
		public void NoServiceAndAnOldShapeImplementerHaveNoMigratedLane()
		{
			Assert.That(BotUnitLeases.IsMigratedLane(null, "HarvesterBotModuleCA"), Is.False, "no registry = classic = not migrated");
			Assert.That(BotUnitLeases.IsMigratedLane(new OldShape(), "HarvesterBotModuleCA"), Is.False, "the default member answers false");
			Assert.That(BotUnitLeases.IsMigratedLane(new Migrated(), "HarvesterBotModuleCA"), Is.True);
			Assert.That(BotUnitLeases.IsMigratedLane(new Migrated(), "ScoutBotModule"), Is.False);
		}

		[Test]
		public void TheRegistryAnswersTheSeamMemberFromItsMigratedSet()
		{
			var set = new HashSet<string> { "HarvesterBotModuleCA" };
			Assert.That(BotUnitLeaseRegistry.IsMigrated(set, "HarvesterBotModuleCA"), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsMigrated(set, "HarvesterBotModuleCA@0"), Is.True, "an instance issuer matches by its type");
			Assert.That(BotUnitLeaseRegistry.IsMigrated(set, "ScoutBotModule"), Is.False);
			Assert.That(BotUnitLeaseRegistry.IsMigrated([], "HarvesterBotModuleCA"), Is.False);

			// The registry's public method has the seam member's name and signature, so it is the implementation (no second copy).
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public bool IsMigratedLane(string issuer) => IsMigrated(Info.MigratedModules, issuer);"));
			Assert.That(Source("mods/CA/Traits/BotModules/IBotUnitLeases.cs"), Does.Contain("bool IsMigratedLane(string issuer) => false;"));
		}

		static string MayIssue()
		{
			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			var from = module.IndexOf("bool HarvestOrderMayIssue(Actor actor)", StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			var to = module.IndexOf("\n\t\t}\n", from, StringComparison.Ordinal);
			return module[from..to];
		}

		[Test]
		public void TheHarvesterClaimHasThreeCasesAndReadsTheRegistryOnlyWhenTheRowIsAblated()
		{
			var body = MayIssue();

			// Case 1: switch off returns before any lease read (classic untouched).
			var switchOff = body.IndexOf("if (!Info.HarvesterSingleOwner)\n\t\t\t\treturn true;", StringComparison.Ordinal);
			var firstLeaseRead = body.IndexOf("BotUnitLeases.Of(player)", StringComparison.Ordinal);
			Assert.That(switchOff, Is.GreaterThan(0));
			Assert.That(firstLeaseRead, Is.GreaterThan(switchOff));

			// Case 3: the registry is asked only inside the ablated branch, with the three arguments in order.
			var ablated = body.IndexOf("if (rowAblated)\n", StringComparison.Ordinal);
			var rule = body.IndexOf("if (!LaneClaim.MustClaim(true, true, BotUnitLeases.IsMigratedLane(leases, nameof(HarvesterBotModuleCA))))\n\t\t\t\t\treturn true;", StringComparison.Ordinal);
			Assert.That(ablated, Is.GreaterThan(switchOff));
			Assert.That(rule, Is.GreaterThan(ablated));
			Assert.That(body.Split("BotUnitLeases.Of(player)").Length - 1, Is.EqualTo(1), "one lease service read serves the registry question and the claim");
			Assert.That(body.Split("IsMigratedLane(").Length - 1, Is.EqualTo(1));

			// Two early passes only (switch off; row ablated on a lane that is not migrated), then the claim's own pass.
			var claim = body.IndexOf("if (BotUnitLeases.TryClaim(leases, actor, nameof(HarvesterBotModuleCA), BotLeasePurpose.Harvest, Info.HarvestLeaseTicks))", StringComparison.Ordinal);
			Assert.That(claim, Is.GreaterThan(rule));
			Assert.That(body[..claim].Split("return true;").Length - 1, Is.EqualTo(2));
		}

		[Test]
		public void TheIssuerAskedAndTheOwnerClaimedAreTheSameName()
		{
			var body = MayIssue();
			Assert.That(body, Does.Contain("BotUnitLeases.IsMigratedLane(leases, nameof(HarvesterBotModuleCA))"));
			Assert.That(body, Does.Contain("BotUnitLeases.TryClaim(leases, actor, nameof(HarvesterBotModuleCA),"));
		}

		[Test]
		public void TheOverrideLineIsDevOnlyAndHoldsNoOrderOrClaim()
		{
			var body = MayIssue();
			var from = body.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal);
			var to = body.IndexOf("#endif", from, StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			var block = body[from..to];
			Assert.That(block, Does.Contain("harvestAblationIgnoredLogged = true;"), "one line per game");
			Assert.That(block, Does.Contain("Log.Write(\"debug\""));
			foreach (var forbidden in new[] { "TryClaim", "QueueOrder", "Begin(", "IssueOrder", "Random" })
				Assert.That(block, Does.Not.Contain(forbidden), forbidden);
		}
	}
}
