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
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ADDON-PLACE-01 (row addon_place_01; USER games g2-g4: add-ons bought, none placed). The rules are tested directly; the world wiring, the arm and the switch row by pins.
	[TestFixture]
	public sealed class AddonPlace01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void AFinishedAddonWithAHostIsPlaced()
		{
			Assert.That(AddonPlaceCA.Decide(false, true, 0), Is.EqualTo(AddonStep.Place), "at the first visit after it is finished");
			Assert.That(AddonPlaceCA.Decide(false, true, AddonPlaceCA.MaxTries - 1), Is.EqualTo(AddonStep.Place), "a refused order is given again");
			Assert.That(AddonPlaceCA.Decide(true, true, 1), Is.EqualTo(AddonStep.Wait), "one order at a time");
		}

		[Test]
		public void AFinishedAddonNeverBlocksTheHeadForGood()
		{
			Assert.That(AddonPlaceCA.Decide(false, false, 0), Is.EqualTo(AddonStep.CancelNoHost), "no accepting host: it leaves the queue with its money");
			Assert.That(AddonPlaceCA.Decide(false, false, 2), Is.EqualTo(AddonStep.CancelNoHost), "the host was lost after an order");
			Assert.That(AddonPlaceCA.Decide(false, true, AddonPlaceCA.MaxTries), Is.EqualTo(AddonStep.CancelRefused), "orders that never take effect end too");

			// From any state, with no order in flight, the next step is Place or a cancel; and an order is in flight for a bounded time only.
			foreach (var host in new[] { false, true })
				for (var tries = 0; tries <= AddonPlaceCA.MaxTries + 1; tries++)
					Assert.That(AddonPlaceCA.Decide(false, host, tries), Is.Not.EqualTo(AddonStep.Wait));

			Assert.That(AddonPlaceCA.OrderInFlight(-1, 5000), Is.False, "no order given yet");
			Assert.That(AddonPlaceCA.OrderInFlight(1000, 1000 + AddonPlaceCA.WaitTicks - 1), Is.True);
			Assert.That(AddonPlaceCA.OrderInFlight(1000, 1000 + AddonPlaceCA.WaitTicks), Is.False, "then it is judged again");
		}

		[Test]
		public void TheAddonThatUnlocksMoreIsAskedForFirst()
		{
			// The yaml order of game g2: the tower add-on stands before the keep.
			var yaml = new[] { ("cannontower_plug", 0), ("castle", 2), ("guardtower_plug", 0), ("keep", 5), ("powerturbine", 0) };
			var order = AddonPlaceCA.ByUnlocks(yaml, a => a.Item2).Select(a => a.Item1).ToArray();
			Assert.That(order, Is.EqualTo(new[] { "keep", "castle", "cannontower_plug", "guardtower_plug", "powerturbine" }), "town hall levels first; equal ones keep their yaml order");
			Assert.That(yaml[0].Item1, Is.EqualTo("cannontower_plug"), "the input is not modified");
		}

		[Test]
		public void AnAddonBehindAFinishedHeadHoldsNoPaidStart()
		{
			// Game g4: a finished tower add-on at the head, keep and guard tower queued behind it, paid_in_flight=2, every upgrade held to the end.
			Assert.That(UpgradeGateCA.BehindFinishedHead(true, false), Is.True, "queued behind a finished head: it draws no cash");
			Assert.That(UpgradeGateCA.BehindFinishedHead(true, true), Is.False, "the head itself is judged by its own remaining cost");
			Assert.That(UpgradeGateCA.BehindFinishedHead(false, false), Is.False, "behind an item still being paid: the queue moves, it counts as before");

			var unit = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			var skip = unit.IndexOf("if (UpgradeSlotBlocked(queue, queued))\n\t\t\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			var count = unit.IndexOf("if (queued.RemainingCost > 0)\n\t\t\t\t\t\t\tpaidQueued++;", StringComparison.Ordinal);
			Assert.That(skip, Is.InRange(0, count), "the blocked item is skipped before the paid count");
			Assert.That(unit.IndexOf("queuedIn[queued.Item] = UpgradeQueueKey(queue);", StringComparison.Ordinal), Is.InRange(0, skip), "it still counts as queued, so it is not bought twice");

			var slot = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.AddonSlot.cs");
			Assert.That(slot, Does.Contain("if (!AddonSlotOn || queued.Done)\n\t\t\t\treturn false;"), "off = every unpaid item counts, as before");
			Assert.That(slot, Does.Contain("UpgradeGateCA.BehindFinishedHead(head.Done, ReferenceEquals(head, queued))"));
			Assert.That(new UnitBuilderBotModuleCAInfo().UpgradeSlotSkipsBlocked, Is.False, "code default off");
		}

		[Test]
		public void TheWiring()
		{
			var main = Source("mods/Cameo/Traits/BotModules/PlugSpawnerBotModuleCA.cs");
			var place = Source("mods/Cameo/Traits/BotModules/PlugSpawnerBotModuleCA.Place.cs");
			Assert.That(main.IndexOf("PlaceFinishedAddons(bot);", StringComparison.Ordinal), Is.InRange(0, main.IndexOf("if (!Info.AddonService", StringComparison.Ordinal)),
				"placing does not depend on the buying service");
			Assert.That(main, Does.Contain("OrderPlugsByUnlocks();"));

			Assert.That(place, Does.Contain("if (!AddonPlaceOn(player))\n\t\t\t\treturn;"), "off = nothing is read and no order is given");
			Assert.That(place, Does.Contain("foreach (var category in Info.AddonPlaceQueues)"), "only the named queues, never one the building manager serves");
			Assert.That(place, Does.Contain("if (head == null || !head.Done ||"), "only a finished head");
			Assert.That(place, Does.Contain("if (plug == null)\n\t\t\t\t\t\tcontinue;"), "only add-ons");
			Assert.That(place, Does.Contain(".OrderBy(a => a.Actor.ActorID)").And.Contain("hosts[BotRng.For(player).Next(hosts.Length)]"), "the maintainer's host rule");
			Assert.That(place, Does.Contain("a.Actor.Owner == player && a.Actor.IsInWorld && !a.Actor.IsDead && a.Trait.AcceptsPlug(plug.Type)"), "own accepting hosts only");
			Assert.That(place, Does.Contain("new Order(\"PlacePlug\", player.PlayerActor, Target.FromCell(world, host.Actor.Location + host.Trait.Info.Offset), false)"));
			Assert.That(place, Does.Contain("ExtraData = queue.Actor.ActorID"), "the queue that holds the item");
			Assert.That(place, Does.Contain("bot.QueueOrder(Order.CancelProduction(queue.Actor, head.Item, 1));"), "no host: the head leaves");
			foreach (var row in new[] { "addon_ready", "addon_placed", "addon_no_host" })
				Assert.That(place, Does.Contain("\"" + row + "\""), row);

			Assert.That(place, Does.Contain("pluggable.Conditions.TryGetValue(plugType, out var condition)").And.Contain("provides.RequiresCondition.Variables.Contains(condition)"),
				"what an add-on unlocks is read from the rules, not from a list");
			Assert.That(place, Does.Not.Contain("keep").And.Not.Contain("lair").And.Not.Contain("stronghold"), "no type names");

			Assert.That(AblationIds.AddonPlace01, Is.EqualTo("addon_place_01"));
			Assert.That(new PlugSpawnerBotModuleCAInfo().AddonPlace, Is.False, "code default off");
			Assert.That(new PlugSpawnerBotModuleCAInfo().AddonPlaceQueues, Is.EquivalentTo(new[] { "BuildingAddons" }));

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tAddonPlace: true\n").Count, Is.EqualTo(1), "the generic plug module");
			Assert.That(Regex.Matches(ai, @"\n\t\tUpgradeSlotSkipsBlocked: true\n").Count, Is.EqualTo(1), "the generic unit builder");
			Assert.That(ai.IndexOf("\tUnitBuilderBotModuleCA@classic:", StringComparison.Ordinal), Is.GreaterThan(ai.IndexOf("\t\tUpgradeSlotSkipsBlocked: true", StringComparison.Ordinal)), "Classic unchanged");

			// QUEUE-SPLIT-01 stays: the add-on queue is in neither list of the generic building manager.
			var generic = ai[ai.IndexOf("\tBaseBuilderBotModuleCA@generic:", StringComparison.Ordinal)..];
			generic = generic[..generic.IndexOf("\n\tBaseBuilderBotModuleCA@classic:", StringComparison.Ordinal)];
			Assert.That(Regex.Match(generic, @"\n\t\tBuildingQueues: ([^\n]*)\n").Groups[1].Value, Does.Not.Contain("BuildingAddons"));
			Assert.That(Regex.Match(generic, @"\n\t\tDefenseQueues: ([^\n]*)\n").Groups[1].Value, Does.Not.Contain("BuildingAddons"));
		}
	}
}
