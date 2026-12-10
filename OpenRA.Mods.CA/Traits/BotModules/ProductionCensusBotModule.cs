#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("T7 shared production census (PLAYTEST_D_PICK_HELPERS_FIX_DESIGN_03_DELTA): a read-only, tri-state picture of the player's OWN production queues.",
		"The pick paths of the pressure family (raid, tank sneak, infantry rush, garrison, anti-air, artillery) read it instead of enumerating the player's queues,",
		"which in a hybrid game are the building queues and answered 'nothing buildable' for every unit. Unknown is never zero: only a Complete census may say none.",
		"Bounded: a few queues are read per bot visit from the shared per-tick queue array, no new world scan. Own queues only. Issues no orders. Not saved.",
		"A bug fix for every bot, unconditional (no switch row).")]
	public class ProductionCensusBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Queue rows read per TICK of elapsed bot time (1-8). A visit reads this many rows for every tick since the previous visit (BotVisitClock.Elapsed, capped at 16 rows),",
			"so a staggered bot (a visit every k ticks) still finishes a pass over N queues in about ceil(N / this) ticks. The census is Complete only while every row is no older than CompleteMaxAgeTicks;",
			"rows are re-read at half that age (125), so Complete holds when ceil(N / this) ticks stay below 125 (N <= 250 at the default 2). If a pass ever exceeds the bound the census stays Incomplete:",
			"NoneBuildable is then never reported, the raid_pick row writes -1 instead of 0, and picks still work from the positives already read. The DEV counters on raid_pick show it.")]
		public readonly int CensusQueuesPerTick = 2;

		[Desc("A row older than this many ticks makes the census Incomplete (50-1000). Rows are re-read at half this age, so a prerequisite gained or lost is seen within the bound.")]
		public readonly int CompleteMaxAgeTicks = 250;

		[Desc("Buildable items read from one queue per visit (16-512). A longer row is read in chunks over several visits and stays Incomplete until the last chunk.")]
		public readonly int MaxItemsPerQueue = 128;

		[Desc("Ticks an order emitted by the request path counts as in flight before the engine shows it in a queue (5-200). Count based; a later slice replaces it with the instance receipt.")]
		public readonly int PendingEmitWindowTicks = 25;

		public override object Create(ActorInitializer init) { return new ProductionCensusBotModule(init.Self, this); }
	}

	public class ProductionCensusBotModule : ConditionalTrait<ProductionCensusBotModuleInfo>, IBotTick, IBotProductionCensus
	{
		readonly World world;
		readonly Player player;
		readonly ProductionCensusCore core = new();
		readonly List<ProductionQueueId> ids = new();
		readonly List<ProductionQueue> queues = new();
		readonly List<int> toRead = new();
		readonly List<ActorInfo> chunk = new();
		readonly Dictionary<uint, int> ordinals = new();
		readonly List<(ProductionQueueId Id, ProductionQueue Queue)> sorted = new();

		// The last tick the census ran, so State/age are read against the world tick of the caller.
		int lastTick = -1;

		public ProductionCensusBotModule(Actor self, ProductionCensusBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
		}

		int QueuesPerTick => Math.Max(1, Math.Min(8, Info.CensusQueuesPerTick));
		int MaxAge => Math.Max(50, Math.Min(1000, Info.CompleteMaxAgeTicks));
		int MaxItems => Math.Max(16, Math.Min(512, Info.MaxItemsPerQueue));
		int EmitWindow => Math.Max(5, Math.Min(200, Info.PendingEmitWindowTicks));

		/// <summary>Disabled = Unavailable: nothing is known, every consumer defers.</summary>
		public ProductionCensusState State => IsTraitDisabled ? ProductionCensusState.Unavailable : core.State(world.WorldTick, MaxAge);

		public int Generation => core.Generation;

		public int OldestRowAge => core.OldestRowAge(world.WorldTick);

		public ProductionCensusCounters Counters => core.Counters;

		void IBotTick.BotTick(IBot bot)
		{
			if (IsTraitDisabled || bot.Player != player)
				return;

			var tick = world.WorldTick;
			if (tick == lastTick)
				return;

			lastTick = tick;
			CollectQueues();
			core.BeginTick(ids);

			var elapsed = Math.Max(1, BotVisitClock.Of(bot).Elapsed);
			core.NextRows(tick, Math.Min(16, QueuesPerTick * elapsed), MaxAge / 2, toRead);
			foreach (var index in toRead)
				ReadRow(index, tick);

			core.NoteVisit(core.State(tick, MaxAge), tick, elapsed);
		}

		// Own queues from the shared per-tick array, sorted by (actor id, nth queue of that actor): a stable identity per queue life.
		void CollectQueues()
		{
			ordinals.Clear();
			sorted.Clear();
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				if (pair.Actor.Owner != player || pair.Actor.IsDead)
					continue;

				ordinals.TryGetValue(pair.Actor.ActorID, out var ordinal);
				ordinals[pair.Actor.ActorID] = ordinal + 1;
				sorted.Add((new ProductionQueueId(pair.Actor.ActorID, ordinal), pair.Trait));
			}

			sorted.Sort(static (a, b) => a.Id.CompareTo(b.Id));
			ids.Clear();
			queues.Clear();
			foreach (var s in sorted)
			{
				ids.Add(s.Id);
				queues.Add(s.Queue);
			}
		}

		void ReadRow(int index, int tick)
		{
			var queue = queues[index];
			var row = core.Rows[index];
			var kind = queue is IBuildLimitReservations
				? ProductionQueueKind.Delivery
				: queue is IHasParallelQueueSlots
					? ProductionQueueKind.Larva
					: queue.Actor == player.PlayerActor ? ProductionQueueKind.PlayerShared : ProductionQueueKind.BuildingHosted;

			var max = MaxItems;
			var skip = row.Staged ? row.Staging.Count : 0;
			chunk.Clear();
			var more = false;
			var seen = 0;
			foreach (var item in queue.BuildableItems())
			{
				if (seen++ < skip)
					continue;

				if (chunk.Count == max)
				{
					more = true;
					break;
				}

				chunk.Add(item);
			}

			var busy = queue.CurrentItem() != null;
			var free = queue is IHasParallelQueueSlots p ? p.AvailableSlots : (queue.AllQueued().Any() ? 0 : 1);
			core.AcceptChunk(index, skip == 0, chunk, more, kind, queue.Info.Type, queue.Enabled, busy, free, tick);
		}

		public ProductionCensusState TryCandidates(Func<ActorInfo, bool> filter, List<CensusCandidate> into)
		{
			if (IsTraitDisabled)
				return ProductionCensusState.Unavailable;

			core.Candidates(filter, into);
			return State;
		}

		/// <summary>Queued plus delivery-reserved copies of this item across the own queues, read live from the shared array (no cursor lag), plus pending emitted orders.</summary>
		public int InFlight(string name)
		{
			if (IsTraitDisabled)
				return 0;

			var n = LiveCount(null, name);
			return n + core.PendingCount(name, world.WorldTick, EmitWindow, LiveAtProducer);
		}

		int LiveAtProducer(uint producerId, string name) => LiveCount(producerId, name);

		// producerId null = every own queue. Queued and reserved are disjoint (a finished delivery leaves the queue), so the sum counts a unit once.
		int LiveCount(uint? producerId, string name)
		{
			var n = 0;
			ActorInfo info = null;
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				if (pair.Actor.Owner != player || (producerId != null && pair.Actor.ActorID != producerId.Value))
					continue;

				foreach (var queued in pair.Trait.AllQueued())
					if (queued.Item == name)
						n++;

				if (pair.Trait is IBuildLimitReservations reservations)
				{
					info ??= world.Map.Rules.Actors.TryGetValue(name, out var found) ? found : null;
					if (info != null)
						n += reservations.ReservedCount(info);
				}
			}

			return n;
		}

		public void NoteEmitted(Actor producer, string item)
		{
			if (IsTraitDisabled || producer == null || item == null)
				return;

			core.NoteEmitted(producer.ActorID, item, world.WorldTick, LiveCount(producer.ActorID, item));
		}
	}
}
