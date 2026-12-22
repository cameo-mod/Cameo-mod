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

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UBA-SPEC-01 L3-P: the six parting sites (order, then release) go through BotMissionLease.OrderThenRelease behind the
	/// registry switch PartingOrderHelper. Off = the inline statements. Static source pins only.
	/// </summary>
	[TestFixture]
	public class PartingOrderHelperTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		static int Count(string text, string needle) => (text.Length - text.Replace(needle, "", StringComparison.Ordinal).Length) / needle.Length;

		const string Lease = "OpenRA.Mods.CA/Traits/BotModules/BotMissionLease.cs";
		const string Engineer = "OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs";
		const string Garrison = "OpenRA.Mods.Cameo/Traits/BotModules/GarrisonContestBotModule.cs";
		const string Cargo = "OpenRA.Mods.Cameo/Traits/BotModules/LoadCargoBotModuleAS.cs";
		const string Garrisoner = "OpenRA.Mods.CA/Traits/BotModules/LoadGarrisonerBotModuleCA.cs";

		[Test]
		public void TheHelperQueuesTheOrderBeforeTheRelease()
		{
			var source = RepoFile(Lease);
			Assert.That(source, Does.Contain("public static void OrderThenRelease(Action<Order> queue, IBotUnitLeases leases, Actor actor, string owner, Order order, BotLeasePurpose? exact)"));
			var queued = source.IndexOf("queue(order);", StringComparison.Ordinal);
			var released = source.IndexOf("EndExact(leases, actor, owner, purpose);", StringComparison.Ordinal);
			Assert.That(queued, Is.GreaterThan(0));
			Assert.That(released, Is.GreaterThan(queued), "the order is queued while the lease is still held");
			Assert.That(source, Does.Contain("public static bool PartingHelperOn(IBotUnitLeases leases) => leases != null && leases.PartingOrderHelperOn;"));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInYaml()
		{
			var registry = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly bool PartingOrderHelper = false;"));
			Assert.That(registry, Does.Contain("public bool PartingOrderHelperOn => Info.PartingOrderHelper;"));
			Assert.That(RepoFile("OpenRA.Mods.CA/Traits/BotModules/IBotUnitLeases.cs"), Does.Contain("bool PartingOrderHelperOn => false;"), "no registry = off");

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Count(yaml, "\t\tPartingOrderHelper: true\n"), Is.EqualTo(1), "armed once, in the generic registry block");
		}

		[Test]
		public void EachParkingSiteUsesTheHelperAndKeepsTheInlineBranch()
		{
			var engineer = RepoFile(Engineer);
			Assert.That(Count(engineer, "BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, a, LeaseOwner, new Order(\"Stop\", a, false), null);"), Is.EqualTo(2), "stuck and superseded");
			Assert.That(Count(engineer, "var move = new Order(\"Move\", mover, Target.FromCell(world, initialBaseCenter), false);"), Is.EqualTo(1), "the pullback Move, built once in PartCaptureHome");
			Assert.That(Count(engineer, "else if (BotMissionLease.PartingHelperOn(leases))\n\t\t\t\tBotMissionLease.OrderThenRelease(bot.QueueOrder, leases, mover, LeaseOwner, move, null);\n\t\t\telse\n\t\t\t{\n\t\t\t\tbot.QueueOrder(move);\n\t\t\t\tBotMissionLease.EndHeld(leases, mover, LeaseOwner);\n\t\t\t}"),
				Is.EqualTo(1), "pullback: the helper, and the inline branch as the last else");
			Assert.That(Count(engineer, "if (BotMissionLease.PartingHelperOn(leases))"), Is.EqualTo(3));

			var garrison = RepoFile(Garrison);
			Assert.That(garrison, Does.Contain("BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, w, LeaseOwner, stop, BotLeasePurpose.Garrison);"));
			Assert.That(garrison, Does.Contain("if (stop != null)"), "the Stop stays conditional on the walker, the release is unconditional");

			var cargo = RepoFile(Cargo);
			Assert.That(cargo, Does.Contain("BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, p.Actor, LeaseOwner, new Order(\"Stop\", p.Actor, false), BotLeasePurpose.Mission);"));

			var garrisoner = RepoFile(Garrisoner);
			Assert.That(garrisoner, Does.Contain("BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, p.Actor, LeaseOwner, new Order(\"Stop\", p.Actor, false), BotLeasePurpose.Garrison);"));
		}

		[Test]
		public void TheSwitchRowIsInTheIncrementSpecAndTheNeutralPinCounts()
		{
			var rows = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(rows, Does.Contain("  uba_parting_helper: neutral"), "effect class row");
			Assert.That(rows, Does.Contain("  uba_parting_helper:                # UBA-SPEC-01 L3-P"), "group row");
			Assert.That(rows, Does.Contain("    BotUnitLeaseRegistry:\n      PartingOrderHelper: true\n"));

			// The stack pins the neutral count and each of the three newly added neutral rows directly in the YAML.
			var classesStart = rows.IndexOf("\neffect_classes:", StringComparison.Ordinal);
			var classesEnd = rows.IndexOf("\ngroups:", classesStart + 1, StringComparison.Ordinal);
			Assert.That(classesStart, Is.GreaterThan(0));
			Assert.That(classesEnd, Is.GreaterThan(classesStart));
			var neutral = System.Text.RegularExpressions.Regex.Matches(rows[classesStart..classesEnd], @"\n  \w+: neutral\b").Count;
			Assert.That(neutral, Is.GreaterThan(0));
			Assert.That(neutral, Is.EqualTo(67), "stack neutral class count");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(rows[classesStart..classesEnd], @"\n  \w+: restraint\b").Count, Is.EqualTo(102));
			Assert.That(System.Text.RegularExpressions.Regex.Matches(rows[classesStart..classesEnd], @"\n  \w+: capability\b").Count, Is.EqualTo(105));
			Assert.That(rows[classesStart..classesEnd], Does.Contain("  issuer_join_01: neutral").And.Contain("  site_release_receipt_01: neutral").And.Contain("  queue_reason_matrix_01: neutral"), "the three stack additions remain neutral");
		}
	}
}
