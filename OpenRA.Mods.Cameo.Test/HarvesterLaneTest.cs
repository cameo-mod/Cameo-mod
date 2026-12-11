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
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH L1 (CONSOLIDATE_FINISH_L1_HARVESTER_PLAN_01 + DELTA_01): HarvesterBotModuleCA is the first migrated (strict) lane. The order gate
	// refuses an order of a migrated module for a unit with no live lease, so these pins hold the conditions the lane's proof rests on.
	[TestFixture]
	public sealed class HarvesterLaneTest
	{
		const string Module = "HarvesterBotModuleCA";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
			Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testPath), ".."));

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		// Pin 1: every order follows a claim. A new order site fails here until it claims the unit first.
		[Test]
		public void EveryOrderSiteOfTheModuleClaimsTheUnitFirst()
		{
			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(Count(module, "QueueOrder("), Is.EqualTo(7), "seven order sites");
			Assert.That(Count(module, "IssueOrder("), Is.EqualTo(0));

			// Five sites sit directly inside a lease block.
			Assert.That(Count(module, "if (HarvestOrderMayIssue("), Is.EqualTo(5));
			var direct = 0;
			var at = 0;
			while ((at = module.IndexOf("if (HarvestOrderMayIssue(", at, StringComparison.Ordinal)) >= 0)
			{
				var lineEnd = module.IndexOf('\n', at);
				var next = module.IndexOf("QueueOrder(", lineEnd, StringComparison.Ordinal);
				var between = module[lineEnd..next];
				Assert.That(between.Trim().TrimStart('{').Trim(), Is.EqualTo("bot."), "the order is the first statement under the lease check");
				direct++;
				at = next;
			}

			Assert.That(direct, Is.EqualTo(5));

			// The idle site: the lease is asked by the switch head, and its only order is under Step.Order.
			const string Head = "switch (HarvesterIdleOrder.StepFor(newSafeResourcePatch.Type != TargetType.Invalid, () => HarvestOrderMayIssue(h.Actor)))";
			var from = module.IndexOf(Head, StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			var idle = module[from..module.IndexOf("return true;", from, StringComparison.Ordinal)];
			Assert.That(Count(idle, "QueueOrder("), Is.EqualTo(1));
			Assert.That(idle, Does.Contain("case HarvesterIdleOrder.Step.Order:\n\t\t\t\t\tbot.QueueOrder("));
			Assert.That(idle, Does.Not.Contain("Step.Refused"));

			// The logistics site: the mission lease is begun, and a refusal skips the unit, before its order.
			const string Begin = "if (!BotMissionLease.Begin(leases, actor, owner, BotLeasePurpose.Harvest, Info.LogisticsReassignCooldownTicks))\n\t\t\t\t\t\tcontinue;";
			var begin = module.IndexOf(Begin, StringComparison.Ordinal);
			Assert.That(begin, Is.GreaterThan(0));
			var order = module.IndexOf("QueueOrder(", begin, StringComparison.Ordinal);
			Assert.That(Count(module[begin..order], "\n\t\t\t\t}\n"), Is.EqualTo(0), "the order is in the same loop body as the claim");
		}

		// Pin 2: the yaml. The value is the type name; the bot that carries the list has the single-owner switch on.
		[Test]
		public void TheGenericBotMigratesExactlyTheHarvesterLaneAndKeepsItsSwitchOn()
		{
			var yaml = Source("packaging/ai.yaml");
			Assert.That(Count(yaml, "MigratedModules:"), Is.EqualTo(1));
			var registry = yaml.IndexOf("\tBotUnitLeaseRegistry:\n", StringComparison.Ordinal);
			// UBA-SPEC-01 L3-E (a268374e9) added the Engineer lane after the harvester lane (EngineerPartingLeaseTest pins the same list).
			var list = yaml.IndexOf("\t\tMigratedModules: ", StringComparison.Ordinal);
			Assert.That(registry, Is.GreaterThan(0));
			Assert.That(list, Is.GreaterThan(registry));
			var laneIds = yaml.Substring(list, yaml.IndexOf('\n', list) - list).Split(": ", 2)[1].Split(", ");
			Assert.That(laneIds, Does.Contain("HarvesterBotModuleCA"), "the harvester lane is in the strict list");
			foreach (var line in yaml[registry..list].Split('\n')[1..])
				Assert.That(line.Length == 0 || line.StartsWith("\t\t", StringComparison.Ordinal), Is.True, "the list is inside the registry block: " + line);

			var generic = yaml.IndexOf("\tHarvesterBotModuleCA@generic:\n", StringComparison.Ordinal);
			var classic = yaml.IndexOf("\tHarvesterBotModuleCA@classic:\n", StringComparison.Ordinal);
			Assert.That(generic, Is.GreaterThan(0));
			Assert.That(classic, Is.GreaterThan(generic));
			Assert.That(yaml[generic..classic], Does.Contain("\t\tHarvesterSingleOwner: true\n"),
				"a migrated lane whose switch is off would issue with no claim and be refused by the gate");

			var migrated = new HashSet<string> { Module };
			Assert.That(BotUnitLeaseRegistry.IsMigrated(migrated, Module), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsMigrated(migrated, Module + "@0"), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsMigrated(new HashSet<string> { Module + "@generic" }, Module + "@0"), Is.False, "an instance name in the yaml migrates nothing");
			Assert.That(nameof(HarvesterBotModuleCA), Is.EqualTo(Module));
		}

		// Pin 3: an expired lease is a refusal for a strict lane, and the emergency flag does not help this module.
		[Test]
		public void AnExpiredHarvestLeaseIsRefusedAtTheStrictGate()
		{
			var ticks = new HarvesterBotModuleCAInfo().HarvestLeaseTicks;
			var emergency = new BotUnitLeaseRegistryInfo().EmergencyModules;
			Assert.That(emergency, Does.Not.Contain(Module));

			var table = new BotLeaseTable<int>(true, 0) { IsGone = _ => false };
			Assert.That(table.TryClaim(1, Module, BotLeasePurpose.Harvest, 0, ticks), Is.True);

			string Holder(int now) => table.LeaseOf(1, now)?.Owner;
			Assert.That(BotOrderGate<int>.Decide(Module + "@0", Holder(23), true, false, emergency, strict: true), Is.EqualTo(BotOrderVerdict.Allow));
			Assert.That(BotOrderGate<int>.Decide(Module + "@0", Holder(ticks - 1), true, false, emergency, strict: true), Is.EqualTo(BotOrderVerdict.Allow));
			Assert.That(Holder(ticks), Is.Null, "expired at its expiry tick");
			Assert.That(BotOrderGate<int>.Decide(Module + "@0", Holder(ticks), true, false, emergency, strict: true), Is.EqualTo(BotOrderVerdict.Refuse));
			Assert.That(BotOrderGate<int>.Decide(Module + "@0", Holder(ticks), true, true, emergency, strict: true), Is.EqualTo(BotOrderVerdict.Refuse),
				"the emergency flag is for the listed modules only");
		}

		// Pin 4: the lease outlives the bot's order queue. A full queue drains ceil(count / quotient) orders per tick; the last order of a full queue
		// must be dispatched long before the Harvest lease taken when it was queued can expire.
		[Test]
		public void TheHarvestLeaseOutlivesTheOrderQueue()
		{
			var bot = new ModularBotInfo();
			var quotient = bot.MinOrderQuotientPerTick;
			var position = bot.MaxQueuedOrders - 1;
			var ticksToDispatch = 0;
			while (position >= 0)
			{
				var queued = position + 1;
				position -= (queued + quotient - 1) / quotient;
				ticksToDispatch++;
			}

			Assert.That(ticksToDispatch, Is.LessThan(100), "the drain is geometric");
			Assert.That(ticksToDispatch, Is.LessThan(new HarvesterBotModuleCAInfo().HarvestLeaseTicks),
				"shortening the lease or slowing the drain below this bound lets a claimed order reach the gate unleased");
		}

		// The DEV row that could switch the claim off is not offered by the increment tools (LaneClaim covers a hand-set ablation).
		[Test]
		public void TheHarvesterSingleOwnerRowIsNotInTheIncrementSwitches()
		{
			var switches = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "ai", "increment_switches.yaml"));
			Assert.That(switches, Does.Not.Contain("harvester_single_owner"));
		}
	}
}
