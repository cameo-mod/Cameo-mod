#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Queues plugs for pluggable buildings through normal paid production.",
		"Each entry maps one plug actor to the host actor names it may be built for.",
		"One module covers every plug kind — the upstream AS module needed one variant per plug.")]
	public partial class PlugSpawnerBotModuleCAInfo : ConditionalTraitInfo
	{
		[Desc("Plug actor name -> comma-separated host actor names the AI may build it for.")]
		public readonly Dictionary<string, string> Plugs = new();

		[Desc("Plug production interval per plug type.")]
		public readonly int Interval = 50;

		[Desc("UPGRADE-QUEUE-02 (add-ons never idle): the add-on service. It is the BuildingAddons producer; the upgrade queue service does not serve it.",
			"False = the module starts no plugs (ablation row pq_addon_service).")]
		public readonly bool AddonService = true;

		[Desc("ZERG-SPAM-01 fixed guard (not learned). After a plug order is silently refused (no queue item appears), wait this many ticks before retrying.",
			"Doubles with each consecutive refusal, up to RetryBackoffCapTicks.")]
		public readonly int RetryBackoffTicks = 25;

		[Desc("ZERG-SPAM-01 fixed guard (not learned): cap for the refusal retry backoff, in ticks.")]
		public readonly int RetryBackoffCapTicks = 1500;

		public override object Create(ActorInitializer init) { return new PlugSpawnerBotModuleCA(init.Self, this); }
	}

	public partial class PlugSpawnerBotModuleCA : ConditionalTrait<PlugSpawnerBotModuleCAInfo>, IBotTick, INotifyCreated
	{
		readonly World world;
		readonly PlugOrderGate orderGate; // ZERG-SPAM-01: one outstanding order per plug, backoff after a silent refusal
		// ALLOC-GC-01 batch 1: the item names held by the owner's queues, filled once per visit and read by every plug kind (was one closure walk per kind).
		readonly HashSet<string> queuedItems = new(StringComparer.Ordinal);
		TechTree techTree;
		AblationLatch ablateAddonService; // UPGRADE-QUEUE-02 ABLATE hook (DEV-only provider; absent in release = always on)

		// plugActor -> (plug type, host name set, prerequisites, actor info)
		readonly Dictionary<string, (string Type, HashSet<string> Hosts, string[] Prerequisites, ActorInfo Info)> plugs = new();
		// UPGRADE-QUEUE-02: no period. The add-on producer checks on every bot visit, so a finished or newly
		// available add-on is replaced at once (user rule: no delay). Info.Interval is kept for config compatibility.

		public PlugSpawnerBotModuleCA(Actor self, PlugSpawnerBotModuleCAInfo info)
			: base(info)
		{
			world = self.World;
			orderGate = new PlugOrderGate(info.RetryBackoffTicks, info.RetryBackoffCapTicks);
		}

		protected override void Created(Actor self)
		{
			techTree = self.Owner.PlayerActor.TraitOrDefault<TechTree>();

			foreach (var kv in Info.Plugs)
			{
				if (!world.Map.Rules.Actors.TryGetValue(kv.Key, out var actorInfo))
					continue;

				var plugInfo = actorInfo.TraitInfoOrDefault<PlugInfo>();
				if (plugInfo == null)
					continue;

				var hosts = kv.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
					.ToHashSet();
				var prereqs = actorInfo.TraitInfos<BuildableInfo>()
					.SelectMany(b => b.Prerequisites)
					.Distinct()
					.ToArray();

				plugs[kv.Key] = (plugInfo.Type, hosts, prereqs, actorInfo);
			}

			// ADDON-PLACE-01: the add-on that unlocks more is asked for first (Place file).
			OrderPlugsByUnlocks();

			base.Created(self);
		}

		bool PrerequisitesMet(string[] prereqs)
		{
			return prereqs.Length == 0 || techTree == null || techTree.HasPrerequisites(prereqs);
		}

		void IBotTick.BotTick(IBot bot)
		{
			var player = bot.Player;

			// ADDON-PLACE-01: a finished add-on is placed, whoever bought it, also while the service starts none (Place file).
			PlaceFinishedAddons(bot);

			if (!Info.AddonService || ablateAddonService.Off(player, AblationIds.AddonService))
				return;

			// AR-4 (fleet orders 2026-10-04b): the owned-host scan is lazy and reads only Pluggable actors, and runs
			// only for a plug kind that is not pending, so an idle check stays cheap.
			List<Actor> owned = null;
			var queues = player.PlayerActor.TraitsImplementing<ProductionQueue>(); // UPGRADE-QUEUE-02 (Sonnet LOW): lazy, no per-visit array

			// ALLOC-GC-01 batch 1: no plug kind, nothing to read. The queues cannot change inside this loop (orders are queued, not applied), so one
			// read of their items serves every plug kind and the order gate sees the same pending flag as the per-kind walk gave it.
			if (plugs.Count == 0)
				return;

			CollectQueuedItems(queues, queuedItems);

			foreach (var (plugActor, plug) in plugs)
			{
				// PERF CP23 (Orchestrator 11-30): the four tests below are pure reads and an order needs all four, so their order
				// changes no order. The tech tree test costs two walks over every actor with a prerequisite trait per plug kind;
				// it used to run first, for every plug kind on every visit. It now runs last, only for a plug that is not pending,
				// has a host and has a queue. Order of tests: pending -> host -> queue -> prerequisites.
				// RC1 overlap note (CP23 x plug step 1): the pending test must stay FIRST with no skip before it. With the plug order
				// gate it is the one test that keeps state, and the gate has to see every plug kind on every visit. Host, queue and
				// prerequisites stay pure reads.

				// Bots buy plugs like players: ordinary StartProduction into a real queue,
				// paid over the plug's build duration, then completed-item PlacePlug via
				// the base builder's Done branch. Demand only fires while an owned host
				// still accepts the plug type, and never duplicates a pending item —
				// ordinary plugs may oversubscribe by design, but a second identical
				// order before the first finishes is pure waste. Superweapon plugs are
				// additionally admission-gated owner-wide by SuperweaponPlugLimit, so a
				// rejected order here is correct behaviour, not an error.
				// ZERG-SPAM-01: the gate also covers a silently refused order (the engine drops StartProduction without
				// queueing when the queue is not enabled), so a refused plug backs off instead of re-ordering every tick.
				if (!orderGate.MayIssue(plugActor, world.WorldTick, queuedItems.Contains(plugActor)))
					continue;

				owned ??= CollectOwnedActors(world.ActorsHavingTrait<Pluggable>(), player);
				if (!HasEligibleHost(owned, plug.Hosts, plug.Type))
					continue;

				// Plugs without a production queue (e.g. the dormant droppod uplink, whose
				// Queue is deliberately unset) resolve no producer and stay unreachable —
				// migrating this module must not silently activate them.
				var queue = QueueForPlug(queues, plug.Info);
				if (queue == null)
					continue;

				// Never queue a plug the tech tree still gates off — plugs that bypass
				// Buildable prerequisites would skip the faction's tech path entirely.
				if (!PrerequisitesMet(plug.Prerequisites))
					continue;

				bot.QueueOrder(Order.StartProduction(queue.Actor, plugActor, 1));
#if CAMEO_DEV_LOGGING
				player.PlayerActor.TraitOrDefault<CashBook>()?.NoteSpendShadowPlug(this, queue, plug.Info);
#endif
				orderGate.Issued(plugActor, world.WorldTick);
			}
		}

		// The first owner queue that can currently produce the plug, else null. Pure seam
		// so queue selection is unit-testable without a World.
		internal static ProductionQueue QueueForPlug(IEnumerable<ProductionQueue> queues, ActorInfo actorInfo)
		{
			return queues.FirstOrDefault(q => q.CanBuild(actorInfo));
		}

		// The item names every owner queue holds (in progress or Done-held): a plug kind is pending while its name is in the set.
		// Same answer as asking every queue for each plug kind in turn, in one pass and with no closure.
		internal static void CollectQueuedItems(IEnumerable<ProductionQueue> queues, HashSet<string> into)
		{
			into.Clear();
			foreach (var q in queues)
				AddItemNames(q.AllQueued(), into);
		}

		// Seam: one queue's items into the set (a boxed list enumerator per queue, nothing per item).
		internal static void AddItemNames(IEnumerable<ProductionItem> items, HashSet<string> into)
		{
			foreach (var i in items)
				into.Add(i.Item);
		}

		// True when an owned host of the plug is in the world and accepts the plug type. Same walk and same order as the former Where/Any chain.
		internal static bool HasEligibleHost(List<Actor> owned, HashSet<string> hosts, string plugType)
		{
			foreach (var x in owned)
			{
				if (!hosts.Contains(x.Info.Name))
					continue;

				foreach (var p in x.TraitsImplementing<Pluggable>())
					if (p.AcceptsPlug(plugType))
						return true;
			}

			return false;
		}

		// AR-4: the interval scan collects the bot's live own actors once for all plug kinds.
		internal static List<Actor> CollectOwnedActors(IEnumerable<Actor> actors, OpenRA.Player owner)
		{
			var owned = new List<Actor>();
			foreach (var actor in actors)
				if (actor.IsInWorld && !actor.IsDead && actor.Owner == owner)
					owned.Add(actor);
			return owned;
		}

	}
}
