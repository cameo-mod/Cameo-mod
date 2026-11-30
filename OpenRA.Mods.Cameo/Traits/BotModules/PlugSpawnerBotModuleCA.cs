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
	public class PlugSpawnerBotModuleCAInfo : ConditionalTraitInfo
	{
		[Desc("Plug actor name -> comma-separated host actor names the AI may build it for.")]
		public readonly Dictionary<string, string> Plugs = new();

		[Desc("Plug production interval per plug type.")]
		public readonly int Interval = 50;

		[Desc("UPGRADE-QUEUE-02 (add-ons never idle): the add-on service. It is the BuildingAddons producer; the upgrade queue service does not serve it.",
			"False = the module starts no plugs (ablation row pq_addon_service).")]
		public readonly bool AddonService = true;

		[Desc("ZERG-LEARN-01: the prior of the learned retry backoff (knob zerg.plug_backoff.ticks, clamp [24, 1500]; ablation zerg_plug_backoff_learn off = this prior). After a plug order is silently refused (no queue item appears), wait this many ticks before retrying.",
			"Doubles with each consecutive refusal, up to RetryBackoffCapTicks.")]
		public readonly int RetryBackoffTicks = 25;

		[Desc("ZERG-LEARN-01: the prior of the learned cap for the refusal retry backoff, in ticks (knob zerg.plug_backoff.cap, clamp [24, 1500]).")]
		public readonly int RetryBackoffCapTicks = 1500;

		[Desc("ZERG-LEARN-01: the prior of the learned settle window (knob zerg.plug_backoff.settle): ticks after an order before a silent refusal is judged.")]
		public readonly int SettleTicks = 24;

		[Desc("ZERG-LEARN-01 switch: read the retry backoff, cap and settle window from the learned knobs.",
			"Code default False (no learned read). Armed True in the generic ai.yaml block only (ruling; Classic has no genericbot).",
			"False = the Info priors, whatever the snapshot holds.")]
		public readonly bool LearnRetryBackoff = false;

		public override object Create(ActorInitializer init) { return new PlugSpawnerBotModuleCA(init.Self, this); }
	}

	public class PlugSpawnerBotModuleCA : ConditionalTrait<PlugSpawnerBotModuleCAInfo>, IBotTick, INotifyCreated
	{
		readonly World world;
		PlugOrderGate orderGate; // ZERG-SPAM-01: one outstanding order per plug, backoff after a silent refusal; built once in Created
		TechTree techTree;
		AblationLatch ablateAddonService;
		AblationLatch ablateZergLearn; // ZERG-LEARN-01 row: off = the Info priors, no learned read
		IBotLearnedKnobs learnedKnobs; // null = priors only (switch off, row ablated, or no provider)

		// plugActor -> (plug type, host name set, prerequisites, actor info)
		readonly Dictionary<string, (string Type, HashSet<string> Hosts, string[] Prerequisites, ActorInfo Info)> plugs = new();
		// UPGRADE-QUEUE-02: no period. The add-on producer checks on every bot visit, so a finished or newly
		// available add-on is replaced at once (user rule: no delay). Info.Interval is kept for config compatibility.

		public PlugSpawnerBotModuleCA(Actor self, PlugSpawnerBotModuleCAInfo info)
			: base(info)
		{
			world = self.World;
		}

		protected override void Created(Actor self)
		{
			techTree = self.Owner.PlayerActor.TraitOrDefault<TechTree>();

			// ZERG-LEARN-01: the retry backoff, cap and settle window come from the learned knobs when the switch is on
			// and the row is not ablated; otherwise the Info values (the priors) are used. The switch is tested first, so the
			// ablation lookup and the provider discovery run only when the switch is on (short-circuit).
			var learnOn = Info.LearnRetryBackoff && !ablateZergLearn.Off(self.Owner, AblationIds.ZergPlugBackoffLearn);
			learnedKnobs = learnOn ? self.Owner.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault() : null;
			var (backoff, cap, settle) = ResolveLearnedTicks(learnedKnobs, Info);
			orderGate = new PlugOrderGate(backoff, cap, settle);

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

			base.Created(self);
		}

		bool PrerequisitesMet(string[] prereqs)
		{
			return prereqs.Length == 0 || techTree == null || techTree.HasPrerequisites(prereqs);
		}

		void IBotTick.BotTick(IBot bot)
		{
			var player = bot.Player;
			if (orderGate == null || !Info.AddonService || ablateAddonService.Off(player, AblationIds.AddonService))
				return;

			// AR-4 (fleet orders 2026-10-04b): the owned-host scan is lazy and reads only Pluggable actors, and runs
			// only for a real candidate (not pending, prerequisites met, queue present), so an idle check stays cheap.
			List<Actor> owned = null;
			var queues = player.PlayerActor.TraitsImplementing<ProductionQueue>(); // UPGRADE-QUEUE-02 (Sonnet LOW): lazy, no per-visit array

			foreach (var (plugActor, plug) in plugs)
			{
				// Never queue a plug the tech tree still gates off — plugs that bypass
				// Buildable prerequisites would skip the faction's tech path entirely.
				if (!PrerequisitesMet(plug.Prerequisites))
					continue;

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
				if (!orderGate.MayIssue(plugActor, world.WorldTick, ItemPending(queues, plugActor)))
					continue;

				owned ??= CollectOwnedActors(world.ActorsHavingTrait<Pluggable>(), player);
				var hasEligibleHost = owned
					.Where(x => plug.Hosts.Contains(x.Info.Name))
					.Any(x => x.TraitsImplementing<Pluggable>().Any(p => p.AcceptsPlug(plug.Type)));

				if (!hasEligibleHost)
					continue;

				// Plugs without a production queue (e.g. the dormant droppod uplink, whose
				// Queue is deliberately unset) resolve no producer and stay unreachable —
				// migrating this module must not silently activate them.
				var queue = QueueForPlug(queues, plug.Info);
				if (queue == null)
					continue;

				bot.QueueOrder(Order.StartProduction(queue.Actor, plugActor, 1));
				orderGate.Issued(plugActor, world.WorldTick);
			}
		}

		// ZERG-LEARN-01 safety bounds (hard guards, not learned, not yaml): every resolved tick value is clamped to
		// [SafetyMinTicks, SafetyMaxTicks]. The gate keeps the cap at or above the backoff and the settle window at one tick or more.
		internal const int SafetyMinTicks = 24;
		internal const int SafetyMaxTicks = 1500;

		internal static class ZergLearnKnobs
		{
			internal const string Backoff = "zerg.plug_backoff.ticks";
			internal const string Cap = "zerg.plug_backoff.cap";
			internal const string Settle = "zerg.plug_backoff.settle";
		}

		// ZERG-LEARN-01 (design 03 section 3): re-resolve the timings when the learned state changes (observed class or
		// main target). Only the timings move; outstanding orders stay. A no-op when the learned read is off.
		// The event source (the classifier / main-target change, Fable) is not wired in this commit; arming waits on that
		// wiring or on a ruling that approves creation-only resolution as the narrower slice.
		internal void ReResolveLearned()
		{
			if (learnedKnobs == null || orderGate == null)
				return;

			var (backoff, cap, settle) = ResolveLearnedTicks(learnedKnobs, Info);
			orderGate.SetTimings(backoff, cap, settle);
		}

		// Superseding ruling (Orchestrator, revised 2026-11-30, relayed by Leader): DESIGN_03 section 3's `unknown` class is withdrawn.
		// ObservedStyle stays null below the confidence bar; while style is null, S_obs takes the seeded 3-factor value and no S row
		// is stepped for that game. This module reads only the provider's resolved values, so it carries no style logic.
		// Each value is RefineryLearn.Resolve: the Info prior when there is no learned value, scaled by the learned permille, then clamped.
		internal static (int Backoff, int Cap, int Settle) ResolveLearnedTicks(IBotLearnedKnobs knobs, PlugSpawnerBotModuleCAInfo info)
		{
			return (RefineryLearn.Resolve(knobs, ZergLearnKnobs.Backoff, info.RetryBackoffTicks, SafetyMinTicks, SafetyMaxTicks),
				RefineryLearn.Resolve(knobs, ZergLearnKnobs.Cap, info.RetryBackoffCapTicks, SafetyMinTicks, SafetyMaxTicks),
				RefineryLearn.Resolve(knobs, ZergLearnKnobs.Settle, info.SettleTicks, SafetyMinTicks, SafetyMaxTicks));
		}

		// The first owner queue that can currently produce the plug, else null. Pure seam
		// so queue selection is unit-testable without a World.
		internal static ProductionQueue QueueForPlug(IEnumerable<ProductionQueue> queues, ActorInfo actorInfo)
		{
			return queues.FirstOrDefault(q => q.CanBuild(actorInfo));
		}

		// True while any of the owner's queues already holds the plug item (in progress or
		// Done-held). Pure seam so the pending dedup is unit-testable without a World.
		internal static bool ItemPending(IEnumerable<ProductionQueue> queues, string itemName)
		{
			return queues.Any(q => q.AllQueued().Any(i => i.Item == itemName));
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
