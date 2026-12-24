#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	public partial class PlugSpawnerBotModuleCAInfo
	{
		[Desc("ADDON-PLACE-01: a finished add-on at the head of a queue in AddonPlaceQueues is placed on an accepting own host, or cancelled when none accepts it.",
			"The add-on that unlocks more is also asked for first. False = nothing here places add-ons (row addon_place_01).")]
		public readonly bool AddonPlace = false;

		[Desc("The queue types whose finished add-ons this module places. Never list a queue the building manager serves (BuildingQueues / DefenseQueues).")]
		public readonly HashSet<string> AddonPlaceQueues = ["BuildingAddons"];
	}

	// ADDON-PLACE-01 (Orchestrator 12-22, REFINERY_ADDON_FINDINGS_ORCH_01 part A). QUEUE-SPLIT-01 took BuildingAddons out of the building manager's queue lists,
	// and only the building manager ordered PlacePlug, so every finished add-on of the Hard bot stayed at the head of its queue. The queue stays out of those lists
	// (the building chooser must not pick there); this step does the one thing that was lost.
	public partial class PlugSpawnerBotModuleCA
	{
		sealed class AddonSeen
		{
			public int OrderTick = -1;
			public int Tries;
			public int Visit;
		}

		readonly Dictionary<ProductionItem, AddonSeen> addonSeen = new();
		readonly List<ProductionItem> addonGone = new();
		AblationLatch ablateAddonPlace;
		CameoLogHub addonLog;
		bool addonLogLooked;
		int addonVisit;

		bool AddonPlaceOn(OpenRA.Player player) => Info.AddonPlace && !ablateAddonPlace.Off(player, AblationIds.AddonPlace01);

		void PlaceFinishedAddons(IBot bot)
		{
			var player = bot.Player;
			if (!AddonPlaceOn(player))
				return;

			var now = world.WorldTick;
			addonVisit++;
			foreach (var category in Info.AddonPlaceQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
				{
					// Only the head can be finished: the queue builds one item at a time.
					var head = queue.AllQueued().FirstOrDefault();
					if (head == null || !head.Done || !world.Map.Rules.Actors.TryGetValue(head.Item, out var info))
						continue;

					// Anything that is not an add-on is completed by the engine itself (a unit leaves its producer).
					var plug = info.TraitInfoOrDefault<PlugInfo>();
					if (plug == null)
						continue;

					if (!addonSeen.TryGetValue(head, out var seen))
					{
						addonSeen.Add(head, seen = new AddonSeen());
						AddonRow(player, "addon_ready", head.Item, plug.Type, 0, 0, null);
					}

					seen.Visit = addonVisit;

					// Maintainer ruling: a random eligible slot, synced BotRng over ActorID-ordered candidates. Read only when there is an order to give.
					var inFlight = AddonPlaceCA.OrderInFlight(seen.OrderTick, now);
					var hosts = inFlight ? null : world.ActorsWithTrait<Pluggable>()
						.Where(a => a.Actor.Owner == player && a.Actor.IsInWorld && !a.Actor.IsDead && a.Trait.AcceptsPlug(plug.Type))
						.OrderBy(a => a.Actor.ActorID)
						.ToArray();

					switch (AddonPlaceCA.Decide(inFlight, hosts != null && hosts.Length > 0, seen.Tries))
					{
						case AddonStep.Place:
						{
							var host = hosts[BotRng.For(player).Next(hosts.Length)];
							seen.OrderTick = now;
							seen.Tries++;
							bot.QueueOrder(new Order("PlacePlug", player.PlayerActor, Target.FromCell(world, host.Actor.Location + host.Trait.Info.Offset), false)
							{
								TargetString = head.Item,
								ExtraLocation = CPos.Zero,
								ExtraData = queue.Actor.ActorID,
								SuppressVisualFeedback = true
							});
							break;
						}

						case AddonStep.CancelNoHost:
						case AddonStep.CancelRefused:
						{
							// The money comes back and the queue is free. The service asks again when a host accepts the add-on.
							addonSeen.Remove(head);
							bot.QueueOrder(Order.CancelProduction(queue.Actor, head.Item, 1));
							AddonRow(player, "addon_no_host", head.Item, plug.Type, hosts.Length, seen.Tries, hosts.Length == 0 ? "no_host" : "place_refused");
							break;
						}
					}
				}

			// A place order was given and the item has left its queue: placed.
			if (addonSeen.Count == 0)
				return;

			addonGone.Clear();
			foreach (var (item, seen) in addonSeen)
				if (seen.Visit != addonVisit)
					addonGone.Add(item);

			foreach (var item in addonGone)
			{
				var seen = addonSeen[item];
				addonSeen.Remove(item);
				if (seen.OrderTick >= 0)
					AddonRow(player, "addon_placed", item.Item, null, 0, seen.Tries, null);
			}
		}

		// Decision rows (topic addon_place). The sink is enabled only where the decision log runs (DEV); elsewhere this returns at once.
		void AddonRow(OpenRA.Player player, string decision, string item, string plugType, int hosts, int tries, string reason)
		{
			if (!addonLogLooked)
			{
				addonLogLooked = true;
				addonLog = world.WorldActor.TraitOrDefault<CameoLogHub>();
			}

			if (addonLog?.Decisions.Enabled != true)
				return;

			addonLog.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "plug_spawner")
				.Int("seat", System.Array.IndexOf(world.Players, player)).Str("topic", "addon_place").Str("decision", decision)
				.Str("item", item).Str("plug_type", plugType).Int("hosts", hosts).Int("tries", tries).Str("reason", reason));
		}

		// Town hall and tech-level add-ons before tower add-ons, with no type list: an add-on counts by what it unlocks. Its host grants a condition for the plug type
		// (Pluggable.Conditions); a ProvidesPrerequisite of that host that needs the condition names a prerequisite; every buildable that asks for it is one unlock.
		void OrderPlugsByUnlocks()
		{
			if (!Info.AddonPlace || plugs.Count < 2)
				return;

			var rules = world.Map.Rules;
			var entries = plugs.ToList();
			var counts = new Dictionary<string, int>();
			foreach (var entry in entries)
				counts[entry.Key] = AddonUnlocks(rules, entry.Value.Type);

			plugs.Clear();
			foreach (var entry in AddonPlaceCA.ByUnlocks(entries, e => counts[e.Key]))
				plugs.Add(entry.Key, entry.Value);
		}

		internal static int AddonUnlocks(Ruleset rules, string plugType)
		{
			var prerequisites = new HashSet<string>();
			foreach (var host in rules.Actors.Values)
				foreach (var pluggable in host.TraitInfos<PluggableInfo>())
				{
					if (pluggable.Conditions == null || !pluggable.Conditions.TryGetValue(plugType, out var condition))
						continue;

					foreach (var provides in host.TraitInfos<ProvidesPrerequisiteInfo>())
						if (provides.RequiresCondition != null && provides.RequiresCondition.Variables.Contains(condition))
							prerequisites.Add(provides.Prerequisite ?? host.Name);
				}

			if (prerequisites.Count == 0)
				return 0;

			var unlocks = 0;
			foreach (var actor in rules.Actors.Values)
				if (actor.TraitInfos<BuildableInfo>().Any(b => b.Prerequisites.Any(p => prerequisites.Contains(p.TrimStart('~')))))
					unlocks++;

			return unlocks;
		}
	}
}
