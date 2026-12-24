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
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// DOCTRINE-FINISH-01 (b): which building types produce a tier-unlocking doctrine, from the rules alone: the type has a Production trait for the doctrine's queue and provides
	/// one of its prerequisites. Per type, one term set per doctrine: the terms hold while the doctrine is still open (none of its exclusions owned, itself not owned).
	/// All holds every producer (a standing one of any kind already serves the doctrine). Rear holds the ones that may be sent to the rear: never a yard, never a type that also
	/// produces mobile units, and never for a doctrine it produces only through a queue that plugs are built from.
	/// </summary>
	public static class TierProducerIndex
	{
		public static (Dictionary<string, List<string[]>> All, Dictionary<string, List<string[]>> Rear) Build(
			IEnumerable<ActorInfo> actors, ISet<string> serviceQueues, Func<string, bool> unlocks)
		{
			var all = actors.ToList();
			var unitQueues = QueuesOf(all, a => a.HasTraitInfo<IMoveInfo>());
			var plugQueues = QueuesOf(all, a => a.HasTraitInfo<PlugInfo>());
			var byToken = new Dictionary<string, List<(ActorInfo Producer, HashSet<string> Queues)>>(StringComparer.Ordinal);
			foreach (var a in all)
			{
				if (!a.HasTraitInfo<BuildingInfo>())
					continue;

				var queues = a.TraitInfos<ProductionInfo>().SelectMany(p => (IEnumerable<string>)p.Produces).Where(q => serviceQueues.Contains(q)).ToHashSet(StringComparer.Ordinal);
				if (queues.Count == 0)
					continue;

				foreach (var token in Provided(a).Distinct(StringComparer.Ordinal))
				{
					if (!byToken.TryGetValue(token, out var producers))
						byToken[token] = producers = [];

					producers.Add((a, queues));
				}
			}

			var index = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
			var rear = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
			foreach (var d in all.OrderBy(a => a.Name, StringComparer.Ordinal))
			{
				if (d.HasTraitInfo<BuildingInfo>())
					continue;

				foreach (var b in d.TraitInfos<BuildableInfo>())
				{
					var queues = b.Queue.Where(q => serviceQueues.Contains(q)).ToArray();
					if (queues.Length == 0 || !unlocks(d.Name))
						continue;

					string[] open = null;
					foreach (var token in b.Prerequisites.Select(p => UpgradeArmyFloorExitCA.RequiredToken(p)).Where(t => t != null).Distinct(StringComparer.Ordinal))
					{
						if (!byToken.TryGetValue(token, out var producers))
							continue;

						foreach (var (producer, produces) in producers)
						{
							if (!queues.Any(produces.Contains))
								continue;

							open ??= OpenTerms(b.Prerequisites, Provided(d).ToArray(), d.Name);
							Add(index, producer.Name, open);
							if (MayBeRear(producer, unitQueues) && queues.Any(q => produces.Contains(q) && !plugQueues.Contains(q)))
								Add(rear, producer.Name, open);
						}
					}
				}
			}

			return (index, rear);
		}

		static void Add(Dictionary<string, List<string[]>> index, string producer, string[] open)
		{
			if (!index.TryGetValue(producer, out var doctrines))
				index[producer] = doctrines = [];

			if (!doctrines.Contains(open))
				doctrines.Add(open);
		}

		// A yard and a producer of mobile units stand where the base grows (USER crawl rule); they are never sent to the rear.
		static bool MayBeRear(ActorInfo producer, HashSet<string> unitQueues) =>
			!producer.HasTraitInfo<BaseBuildingInfo>()
			&& !producer.TraitInfos<ProductionInfo>().SelectMany(p => (IEnumerable<string>)p.Produces).Any(q => unitQueues.Contains(q));

		static HashSet<string> QueuesOf(List<ActorInfo> actors, Func<ActorInfo, bool> kind) =>
			actors.Where(kind).SelectMany(a => a.TraitInfos<BuildableInfo>()).SelectMany(b => (IEnumerable<string>)b.Queue).ToHashSet(StringComparer.Ordinal);

		/// <summary>The tech-tree terms that hold while the doctrine can still be bought: its own exclusions, and "not owned" by its own name (else by all it provides).</summary>
		public static string[] OpenTerms(IEnumerable<string> prerequisites, IReadOnlyCollection<string> provided, string name) =>
			prerequisites.Where(p => p.Replace("~", "").StartsWith('!')).Select(p => p.Replace("~", ""))
				.Concat((provided.Contains(name) ? new[] { name } : provided).Select(p => "!" + p))
				.Distinct(StringComparer.Ordinal).ToArray();

		static IEnumerable<string> Provided(ActorInfo info) => info.TraitInfos<ITechTreePrerequisiteInfo>().SelectMany(p => p.Prerequisites(info));
	}

	// DOCTRINE-FINISH-01: the bot's side of both rows. The doctrine test is the upgrade service's own (UnitBuilderBotModuleCA.TierUnlocks); no type names.
	public partial class BaseBuilderBotModuleCA
	{
		const int TierProducerRefreshTicks = 100;

		AblationLatch ablateTierFinishHold;
		AblationLatch ablateTierProducerRear;
		bool TierFinishHoldOn => Info.TierFinishHold && switchesActive && !ablateTierFinishHold.Off(player, AblationIds.TierFinishHold01);
		bool TierProducerRearOn => Info.TierProducerRear && switchesActive && !ablateTierProducerRear.Off(player, AblationIds.TierProducerRear01);

		readonly TierFinishHold tierFinishHold = new();
		UnitBuilderBotModuleCA tierUnitBuilder;
		Dictionary<string, List<string[]>> tierProducers;
		Dictionary<string, List<string[]>> tierRearProducers;
		TechTree tierTechTree;
		int tierHoldTick = -1;
		readonly Dictionary<string, (int Tick, bool Rear)> tierRear = new(StringComparer.Ordinal);

		// Built while the game loads: the rules do not change after that.
		void TierDoctrineCreated(Actor self)
		{
			if (!player.IsBot || (!Info.TierFinishHold && !Info.TierProducerRear))
				return;

			tierUnitBuilder = self.Owner.PlayerActor.TraitsImplementing<UnitBuilderBotModuleCA>().FirstOrDefault();
			tierTechTree = self.Owner.PlayerActor.TraitOrDefault<TechTree>();
			if (tierUnitBuilder != null && Info.TierProducerRear)
				(tierProducers, tierRearProducers) = TierProducerIndex.Build(
					world.Map.Rules.Actors.Values, tierUnitBuilder.Info.UpgradeServiceQueues.ToHashSet(StringComparer.Ordinal), tierUnitBuilder.TierUnlocks);

#if CAMEO_DEV_LOGGING
			if (tierProducers != null && CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({self.Owner.ClientIndex}): TIER-PRODUCER-INDEX rear=[{string.Join(",", tierRearProducers.Keys.OrderBy(n => n, StringComparer.Ordinal))}] "
					+ $"never_rear=[{string.Join(",", tierProducers.Keys.Where(n => !tierRearProducers.ContainsKey(n)).OrderBy(n => n, StringComparer.Ordinal))}]");
#endif
		}

		/// <summary>(a) Extra defences (S9) and the optional crawl link wait now. Read once per tick; everything else goes on.</summary>
		internal bool TierFinishHolds()
		{
			if (tierUnitBuilder == null || !TierFinishHoldOn)
				return false;

			var now = world.WorldTick;
			if (tierHoldTick == now)
				return tierFinishHold.Holding;

			tierHoldTick = now;
			ProductionItem paying = null;
			foreach (var category in tierUnitBuilder.Info.UpgradeServiceQueues)
			{
				foreach (var queue in AIUtils.FindQueues(player, category))
				{
					var item = queue.CurrentItem();
					if (item == null || !item.Started || item.Done || item.Paused || item.RemainingCost <= 0 || !tierUnitBuilder.TierUnlocks(item.Item))
						continue;

					paying = item;
					break;
				}

				if (paying != null)
					break;
			}

#if CAMEO_DEV_LOGGING
			var was = (tierFinishHold.Holding, tierFinishHold.Spent);
#endif
			tierFinishHold.Step(now, paying, paying?.TotalCost ?? 0, paying?.TotalTime ?? 0, paying?.RemainingCost ?? 0, CashLedger.Bank(playerResources));
#if CAMEO_DEV_LOGGING
			if (was != (tierFinishHold.Holding, tierFinishHold.Spent))
				TierHoldRow(paying);
#endif
			return tierFinishHold.Holding;
		}

		/// <summary>(b) The type is the only producer of a tier doctrine that is still open: no standing building can produce that doctrine. Placed like a fragile building, never a crawl link.</summary>
		public bool IsTierProducerRear(string name)
		{
			if (tierRearProducers == null || tierTechTree == null || name == null || !tierRearProducers.TryGetValue(name, out var doctrines) || !TierProducerRearOn)
				return false;

			var now = world.WorldTick;
			if (tierRear.TryGetValue(name, out var last) && now - last.Tick < TierProducerRefreshTicks)
				return last.Rear;

			// A doctrine another standing building can produce asks for nothing here; the first open one ends the tech-tree scans.
			var standing = world.ActorsHavingTrait<Production>().Where(a => a.Owner == player && a.IsInWorld && !a.IsDead && tierProducers.ContainsKey(a.Info.Name))
				.Select(a => a.Info.Name).ToHashSet(StringComparer.Ordinal);
			var rear = doctrines.Any(d => !standing.Any(s => tierProducers[s].Contains(d)) && tierTechTree.HasPrerequisites(d));
			tierRear[name] = (now, rear);
			return rear;
		}

#if CAMEO_DEV_LOGGING
		void TierHoldRow(ProductionItem item)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "tier_finish_hold")
				.Str("reason", tierFinishHold.Holding ? "short_of_cash" : tierFinishHold.Spent ? "time_bound" : item == null ? "doctrine_done_or_lost" : "bank_covers_rest")
				.Str("item", item?.Item).Int("remaining_cost", item?.RemainingCost ?? 0).Int("remaining_time", item?.RemainingTime ?? 0)
				.Long("bank", CashLedger.Bank(playerResources)));
		}

		const int BuildableFilterTicks = 25;
		readonly HashSet<string> buildableFilterKnown = new(StringComparer.Ordinal);
		readonly Dictionary<(uint Producer, string Queue, string Name), (int Tick, string Reason, string Missing)> buildableFilterRows = new();
#endif

		/// <summary>The types BuildableFilterRow can write a row for; empty while the index is not built.</summary>
		internal IReadOnlyCollection<string> TierRearProducerNames => (IReadOnlyCollection<string>)tierRearProducers?.Keys ?? System.Array.Empty<string>();

		/// <summary>(c) DEV only: why S5 cannot start a tier producer (its StageCap refusal), one row per change. Only types this bot's queue has listed once: no rows for other factions.</summary>
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void BuildableFilterRow(ProductionQueue queue, bool offered, string name)
		{
#if CAMEO_DEV_LOGGING
			if (offered || tierRearProducers == null || !tierRearProducers.ContainsKey(name) || tierTechTree == null)
				return;

			var now = world.WorldTick;
			var key = (queue.Actor.ActorID, queue.Info.Type, name);
			var known = buildableFilterRows.TryGetValue(key, out var last);
			if (known && now - last.Tick < BuildableFilterTicks)
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			var info = world.Map.Rules.Actors[name];
			var listed = queue.AllItems().Contains(info);
			if (listed)
				buildableFilterKnown.Add(name);

			if (sink?.Enabled != true || !buildableFilterKnown.Contains(name))
				return;

			var buildable = queue.BuildableItems().Contains(info);
			var terms = info.TraitInfos<BuildableInfo>().Where(b => b.Queue.Contains(queue.Info.Type)).SelectMany(b => (IEnumerable<string>)b.Prerequisites);
			var missing = buildable ? "" : string.Join(",", terms.Where(p => !tierTechTree.HasPrerequisites([p])));
			var allowed = StartAllowed(info);
			var foundation = NoFoundationArmed && FoundationExclusion.Without([info], FoundationTypes).Count == 0;
			var reason = !queue.Enabled ? "queue_disabled" : missing.Length > 0 ? "missing_prerequisite" : !listed ? "not_listed" : !buildable ? "engine_not_buildable"
				: !allowed ? "start_limit" : foundation ? "no_foundation" : "passes_now";
			buildableFilterRows[key] = (now, reason, missing);
			if (known && last.Reason == reason && last.Missing == missing)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", now, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "buildable_filter").Str("reason", reason)
				.Str("item", name).Str("queue", queue.Info.Type).Long("producer", queue.Actor.ActorID)
				.Bool("enabled", queue.Enabled).Bool("listed", listed).Bool("engine_buildable", buildable).Str("missing", missing)
				.Bool("start_allowed", allowed).Int("start_limit", StartLimit(info)).Bool("foundation_excluded", foundation));
#endif
		}
	}
}
