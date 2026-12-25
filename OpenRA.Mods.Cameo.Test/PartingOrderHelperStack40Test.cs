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
using OpenRA;
using OpenRA.Mods.CA.Traits;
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
			Assert.That(registry, Does.Contain("public readonly bool TransportPartingLease = false;"));
			Assert.That(registry, Does.Contain("public bool TransportPartingLeaseOn => Info.TransportPartingLease;"));
			Assert.That(RepoFile("OpenRA.Mods.CA/Traits/BotModules/IBotUnitLeases.cs"), Does.Contain("bool PartingOrderHelperOn => false;"), "no registry = off");

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Count(yaml, "\t\tPartingOrderHelper: true\n"), Is.EqualTo(1), "armed once, in the generic registry block");
			Assert.That(Count(yaml, "\t\tTransportPartingLease: true\n"), Is.EqualTo(1));
		}

		#pragma warning disable CS0618
		sealed class LeaseProbe : IBotUnitLeases
		{
			public int Now { get; set; }
			public int ExpiresAt { get; private set; }
			string owner;
			BotLeasePurpose purpose;
			int acquiredTick;

			public bool TryClaim(Actor actor, string nextOwner, BotLeasePurpose nextPurpose, int durationTicks)
			{
				if (LeaseOf(actor) is BotLease held && held.Owner != nextOwner)
					return false;
				owner = nextOwner;
				purpose = nextPurpose;
				acquiredTick = Now;
				ExpiresAt = durationTicks > 0 ? Now + durationTicks : int.MaxValue;
				return true;
			}

			public void Release(Actor actor, string releaseOwner)
			{
				if (LeaseOf(actor) is BotLease held && held.Owner == releaseOwner)
					owner = null;
			}

			public bool IsClaimedByOther(Actor actor, string caller) => LeaseOf(actor) is BotLease held && held.Owner != caller;
			public BotLease? LeaseOf(Actor actor) => owner == null || Now >= ExpiresAt ? null : new BotLease(owner, purpose, acquiredTick, ExpiresAt, 1);
			public bool Preempt(Actor actor, string nextOwner, BotLeasePurpose nextPurpose, int durationTicks) => false;
			public bool Transfer(Actor actor, string nextOwner, BotLeasePurpose nextPurpose, int durationTicks) => false;
		}
		#pragma warning restore CS0618

		[Test]
		public void OrderThenPartKeepsTheStrictLeaseUntilTheDrainWindowEnds()
		{
			const string owner = "LoadCargoBotModuleAS";
			var purpose = BotLeasePurpose.Mission;
			var leases = new LeaseProbe { Now = 100 };
			Assert.That(leases.TryClaim(null, owner, purpose, 400), Is.True);

			var queued = 0;
			BotMissionLease.OrderThenPart(order =>
			{
				Assert.That(order, Is.Not.Null);
				Assert.That(leases.LeaseOf(null)?.Owner, Is.EqualTo(owner), "the queued Stop has its owner's live lease");
				queued++;
			}, leases, null, owner, new Order("Stop", null, false), purpose, 25);

			Assert.That(queued, Is.EqualTo(1));
			Assert.That(leases.LeaseOf(null)?.Owner, Is.EqualTo(owner), "the strict gate sees the live owner during the parting window");
			leases.Now = 124;
			Assert.That(leases.LeaseOf(null)?.Owner, Is.EqualTo(owner));
			leases.Now = 125;
			Assert.That(leases.LeaseOf(null), Is.Null, "the parting lease ends at 25 ticks");
			Assert.That(leases.TryClaim(null, "next-owner", purpose, 50), Is.True);
		}

		[Test]
		public void AFailedPartingRenewalLeavesAnotherOwnersLeaseAlone()
		{
			var leases = new LeaseProbe { Now = 10 };
			const string other = "OtherModule";
			Assert.That(leases.TryClaim(null, other, BotLeasePurpose.Garrison, 100), Is.True);
			var queued = 0;

			BotMissionLease.OrderThenPart(_ => queued++, leases, null, "GarrisonContestBotModule", new Order("Stop", null, false),
				BotLeasePurpose.Garrison, 25);

			Assert.That(queued, Is.EqualTo(1));
			Assert.That(leases.LeaseOf(null)?.Owner, Is.EqualTo(other));
			Assert.That(leases.ExpiresAt, Is.EqualTo(110));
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
			Assert.That(cargo, Does.Contain("BotMissionLease.OrderThenPart(bot.QueueOrder, leases, p.Actor, LeaseOwner, new Order(\"Stop\", p.Actor, false), BotLeasePurpose.Mission, 25);"));
			Assert.That(garrisoner, Does.Contain("BotMissionLease.OrderThenPart(bot.QueueOrder, leases, p.Actor, LeaseOwner, new Order(\"Stop\", p.Actor, false), BotLeasePurpose.Garrison, 25);"));
			Assert.That(garrison, Does.Contain("BotMissionLease.OrderThenPart(bot.QueueOrder, leases, w, LeaseOwner, stop, BotLeasePurpose.Garrison, 25);"));
			Assert.That(engineer, Does.Contain("BotMissionLease.OrderThenPart(bot.QueueOrder, leases, a, LeaseOwner, order, purpose, Info.PartingLeaseTicks);"));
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
			Assert.That(neutral, Is.EqualTo(87), "stack neutral class count");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(rows[classesStart..classesEnd], @"\n  \w+: restraint\b").Count, Is.EqualTo(157));
			Assert.That(System.Text.RegularExpressions.Regex.Matches(rows[classesStart..classesEnd], @"\n  \w+: capability\b").Count, Is.EqualTo(144));
			Assert.That(rows[classesStart..classesEnd], Does.Contain("  issuer_join_01: neutral").And.Contain("  site_release_receipt_01: neutral").And.Contain("  queue_reason_matrix_01: neutral"), "the three stack additions remain neutral");
		}
	}
}
