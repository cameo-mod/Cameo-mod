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
using System.Diagnostics;
using OpenRA.Mods.Common.Traits;
#if CAMEO_DEV_LOGGING
using OpenRA.Primitives;
#endif

namespace OpenRA.Mods.CA.Traits
{
	// IDLE-QUEUE F0-reduced (IDLE_QUEUE_01_DESIGN_01 section F0, DESIGN_02 N2 and the mcv_paygo row; Orchestrator ruling 12-12). A DEV measurement: decision-log rows only,
	// no behaviour, no flag, no yaml. Every field and body here exists only with CAMEO_DEV_LOGGING; the hooks are [Conditional], so a release build drops the calls and
	// their arguments and compiles to the code before this commit. Observation only: nothing here is read by a production decision, nothing orders, nothing draws.
	// The INotifyOtherProduction listener (Sol F1) is declared in a DEV-only partial at the end of this file (Sol re-review of e9016642): a release build registers no
	// production listener, so Production.cs dispatches to nothing new.
	//   (i)   the pick's no-candidate reason is split (IdleQueueF0CA.NoCandidateReason), see PickNone and F0CappedPick (an empty buildable list is no_buildable, Sol F3);
	//   (ii)  unit_queue_busy {queue, factory_id, occurrence, type, ticks_empty_buildable, ticks_empty_nothing_buildable, ticks_busy, ticks_disabled, ticks_observed,
	//         samples, window, gate}, one row per unit queue instance at each state dump (occurrence = the trait-order index among same-type siblings of one actor,
	//         Sol F2). The ticks are sampled at the bot visits (and at the dump): the ticks since a queue's last sample go to the state it shows now, and an interval
	//         touching a disabled sample goes to ticks_disabled (IdleQueueF0CA.QueueTally). No cash split (USER 12-12: no saving and no reserves).
	//         gate = the queue's last non-queued pick reason in the window, "none" when it had none;
	//   (iii) mcv_paygo {queue, factory_id, producer_id, unit, order_tick, finish, outcome, candidates}: order_tick = the tick an MCV start was ORDERED in a queue
	//         (not the tick production began); finish = the tick the production notification named a real producer and the MCV (Sol F1). outcome = matched |
	//         ambiguous | unmatched | left_queue | left_queue_after_ambiguous (IdleQueueF0CA.MatchProduced); only a matched row carries both ticks.
	public partial class UnitBuilderBotModuleCA
	{
#if CAMEO_DEV_LOGGING
		// The bot visits closer than this are not sampled again (the dump always samples).
		const int F0SampleMinTicks = 10;

		sealed class F0QueueTally : IdleQueueF0CA.QueueTally
		{
			public readonly ProductionQueue Queue;
			public string Gate;
			public UpgradeIdleWindow Service;

			public F0QueueTally(ProductionQueue queue, int occurrence)
				: base(queue.Actor.ActorID, queue.Info.Type, occurrence)
			{
				Queue = queue;
			}
		}

		sealed class F0McvStart : IdleQueueF0CA.McvStart
		{
			public readonly ProductionQueue Queue;

			public F0McvStart(ProductionQueue queue, string unit, bool playerQueue, int orderTick)
				: base(unit, queue.Actor.ActorID, playerQueue, orderTick)
			{
				Queue = queue;
			}
		}

		readonly Dictionary<ProductionQueue, F0QueueTally> f0Tallies = new();
		readonly List<F0QueueTally> f0DumpTallies = [];
		readonly List<F0McvStart> f0McvStarts = [];
		int f0WindowStart = -1;
		int f0LastSample = -1;
		ISet<string> f0McvTypes;

		// Sol F2: factory id, queue type, then the trait occurrence, so same-actor same-type siblings have distinct keys and a deterministic order.
		static readonly Comparison<IdleQueueF0CA.QueueTally> F0ByFactory = IdleQueueF0CA.CompareTallies;

		static readonly Func<ProductionQueue, string> F0QueueType = q => q.Info.Type;

		F0QueueTally F0TallyOf(ProductionQueue queue)
		{
			// the occurrence is read once per queue instance, from its actor's trait order (the order the service's sibling key uses)
			if (!f0Tallies.TryGetValue(queue, out var tally))
				f0Tallies[queue] = tally = new F0QueueTally(queue, IdleQueueF0CA.Occurrence(queue.Actor.TraitsImplementing<ProductionQueue>(), queue, F0QueueType));

			return tally;
		}

		// (i) The split reason of a roll that came back with no candidate, from the facts the roll itself left: the cash filter flag, the fill's refused names and
		// the roll's exclusion list (filled only in a DEV build, as this method is). A missing unit table returns before the list is cleared: nothing is listed then.
		string F0NoCandidateReason(int refused)
		{
			var excluded = 0;
			var capped = 0;
			var table = Info.UnitsToBuild;
			if (table != null && table.Count > 0)
			{
				foreach (var entry in rollExcluded)
				{
					excluded++;
					if (entry.EndsWith(IdleQueueF0CA.CappedOutSuffix, StringComparison.Ordinal))
						capped++;
				}
			}

			return IdleQueueF0CA.NoCandidateReason(rollNoneAffordable, refused, excluded, capped);
		}

		bool F0IsMcv(string name)
		{
			if (f0McvTypes == null)
			{
				// a local look-up: the shared mcvManager field is left to its own owners
				var manager = mcvManager ?? player.PlayerActor.TraitsImplementing<McvExpansionManagerBotModule>().FirstEnabledTraitOrDefault();
				if (manager == null)
					return false;

				var info = manager.Info;
				f0McvTypes = info.ConstructionMcvTypes.Count > 0 ? info.ConstructionMcvTypes : info.McvTypes;
			}

			return f0McvTypes.Contains(name);
		}

		static bool F0QueueHolds(ProductionQueue queue, string unit)
		{
			foreach (var item in queue.AllQueued())
				if (item.Item == unit)
					return true;

			return false;
		}

		BotDecisionLine F0McvLine(int tick, ProductionQueue queue, long producerId, string unit, int orderTick, int finish, string outcome, int candidates) =>
			BotDecisionLine.Begin(IdleQueueF0CA.McvRowKind, tick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("queue", queue?.Info.Type)
				.Long("factory_id", queue == null ? -1L : queue.Actor.ActorID)
				.Long("producer_id", producerId)
				.Str("unit", unit)
				.Int("order_tick", orderTick)
				.Int("finish", finish)
				.Str("outcome", outcome)
				.Int("candidates", candidates);
#endif

		/// <summary>(ii) One sample of every unit queue of this player, from the per-tick shared queue array (no world scan). O(queues), no allocation for a list-backed queue.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0SampleQueues(bool force)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			var now = world.WorldTick;
			if (!force && f0LastSample >= 0 && now - f0LastSample < F0SampleMinTicks)
				return;

			f0LastSample = now;
			if (f0WindowStart < 0)
				f0WindowStart = now;

			foreach (var pair in AIUtils.SharedQueues(world))
			{
				var queue = pair.Trait;
				if (pair.Actor.Owner != player || Array.IndexOf(Info.UnitQueues, queue.Info.Type) < 0)
					continue;

				// Sol F2: the shared array keeps the disabled queues (FindQueues drops them): a disabled queue is Disabled, never idle; only an enabled empty queue is
				// asked for its buildable list
				var enabled = queue.Enabled;
				var hasItem = enabled && IdleQueueF0CA.HasAny(queue.AllQueued());
				var state = IdleQueueF0CA.Classify(enabled, hasItem, enabled && !hasItem && IdleQueueF0CA.HasAny(queue.BuildableItems()));
				if (Info.QueueReasonMatrix && DecisionLogOn)
					QueueReasonObserve(queue, "sample", state.ToString(), null, -1, -1, true, force);
				if (ServicePopulation(queue))
				{
					var tally = F0TallyOf(queue);
					(tally.Service ??= new UpgradeIdleWindow()).SampleQueue(tally, now, state);
					continue;
				}

				F0TallyOf(queue).Sample(now, state);
			}
#endif
		}

		/// <summary>(ii) The gate field: the last pick reason of a queue in this window that did not queue a unit.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0NoteGate(ProductionQueue queue, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (queue == null || reason == "queued")
				return;

			F0TallyOf(queue).Gate = reason;
#endif
		}

		/// <summary>
		/// (i) A queue the item-aware cap skips as a whole before any roll. Sol F3: the release skip also fires on an EMPTY buildable list, so the reason is told apart
		/// by the set: pool_empty:no_buildable (nothing was buildable) or pool_empty:cappedout (every buildable item capped). The skip itself is unchanged.
		/// </summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0CappedPick(ProductionQueue queue)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			var buildable = 0;
			var capped = 0;
			foreach (var a in queue.BuildableItems())
			{
				buildable++;
				if (CappedOut(a))
					capped++;
			}

			// a mixed set does not reach the skip (CapSkipReason null): the cap reason stays the fallback rather than a guess
			NotePick(queue, IdleQueueF0CA.CapSkipReason(buildable, capped) ?? IdleQueueF0CA.PoolEmptyCappedOut, null, 0, 0, false);
#endif
		}

		/// <summary>(iii) An MCV start was ordered in <paramref name="queue"/> (any of the three MCV start paths): the ORDER tick and the queue's actor are kept. Any other unit is ignored.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0McvStarted(ProductionQueue queue, string unit)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn || queue == null || !F0IsMcv(unit))
				return;

			// a player-level queue produces from a building, never from the player actor: its completions are written ambiguous, not guessed
			f0McvStarts.Add(new F0McvStart(queue, unit, queue.Actor == player.PlayerActor, world.WorldTick));
#endif
		}

		/// <summary>
		/// (iii) Sol F1: a production notification of this player's MCV, with the real producer. Exactly one open start of the type at that producer (and no open
		/// player-level start of the type) is matched and closed; more than one candidate is ambiguous and none is unmatched, both written without a duration.
		/// A unit entering the world by any other path (a transport, a spawn) closes nothing.
		/// </summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0McvProduced(Actor producer, Actor produced)
		{
#if CAMEO_DEV_LOGGING
			if (producer == null || produced == null || produced.Owner != player || !DecisionLogOn || !F0IsMcv(produced.Info.Name))
				return;

			var now = world.WorldTick;
			var unit = produced.Info.Name;
			var match = IdleQueueF0CA.MatchProduced(f0McvStarts, unit, producer.ActorID, out var index, out var candidates);
			if (match == IdleQueueF0CA.McvMatch.Matched)
			{
				var open = f0McvStarts[index];
				f0McvStarts.RemoveAt(index);
				decisionHub.Decisions.Commit(F0McvLine(now, open.Queue, producer.ActorID, unit, open.OrderTick, now, IdleQueueF0CA.McvMatched, 1));
				return;
			}

			if (match == IdleQueueF0CA.McvMatch.Ambiguous)
				IdleQueueF0CA.NoteAmbiguous(f0McvStarts, unit, producer.ActorID);

			var outcome = match == IdleQueueF0CA.McvMatch.Ambiguous ? IdleQueueF0CA.McvAmbiguous : IdleQueueF0CA.McvUnmatched;
			decisionHub.Decisions.Commit(F0McvLine(now, null, producer.ActorID, unit, -1, now, outcome, candidates));
#endif
		}

		/// <summary>
		/// (ii) and (iii) at the state dump: one unit_queue_busy row per sampled queue instance (sorted by factory id, queue type, then trait occurrence), the window
		/// reset, and every open MCV start whose MCV left its queue at two dumps in a row with no matched production notification written with finish -1 and outcome
		/// left_queue (or left_queue_after_ambiguous when an ambiguous completion named it as a candidate). Two dumps: a notification on a dump tick lands later that tick.
		/// </summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0DescribeState(IBotDecisionSink sink, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			F0SampleQueues(true);
			if (Info.QueueReasonMatrix)
				QueueReasonFlush();
			var window = f0WindowStart < 0 ? 0 : tick - f0WindowStart;
			f0WindowStart = tick;
			var seat = DecisionSeat;

			f0DumpTallies.Clear();
			foreach (var tally in f0Tallies.Values)
				f0DumpTallies.Add(tally);

			f0DumpTallies.Sort(F0ByFactory);
			foreach (var t in f0DumpTallies)
			{
				var queue = t.Queue;
				var line = BotDecisionLine.Begin(IdleQueueF0CA.BusyRowKind, tick, ModuleId)
					.Int("seat", seat)
					.Str("queue", t.QueueType)
					.Long("factory_id", t.FactoryId)
					.Int("occurrence", t.Occurrence)
					.Str("type", queue.Actor.Info.Name)
					.Int("ticks_empty_buildable", t.EmptyBuildable)
					.Int("ticks_empty_nothing_buildable", t.EmptyNothingBuildable)
					.Int("ticks_busy", t.Busy)
					.Int("ticks_disabled", t.Disabled)
					.Int("ticks_observed", t.Observed)
					.Int("samples", t.Samples)
					.Int("window", window)
					.Str("gate", t.Gate ?? IdleQueueF0CA.NoGate);
				t.Service?.Append(line);
				sink.Commit(line);

				t.ResetWindow();
				t.Gate = null;

				// a destroyed or captured factory writes its last window once, then leaves
				if (queue.Actor.IsDead || queue.Actor.Owner != player)
					f0Tallies.Remove(queue);
			}

			for (var i = 0; i < f0McvStarts.Count;)
			{
				var open = f0McvStarts[i];
				var gone = open.Queue.Actor.IsDead || open.Queue.Actor.Owner != player || !F0QueueHolds(open.Queue, open.Unit);
				if (!gone || tick - open.OrderTick <= McvOrderLatencyTicks)
				{
					open.Missing = false;
					i++;
					continue;
				}

				if (!open.Missing)
				{
					open.Missing = true;
					i++;
					continue;
				}

				sink.Commit(F0McvLine(tick, open.Queue, -1L, open.Unit, open.OrderTick, -1, IdleQueueF0CA.LeftQueueOutcome(open), 0));
				f0McvStarts.RemoveAt(i);
			}
#endif
		}
	}

#if CAMEO_DEV_LOGGING
	// Sol F1 and the re-review of e9016642: the production notification names the real producer and the produced actor (the TeamExpand pattern). The interface is
	// declared only in a DEV build, so a release build registers no listener and the engine's per-production dispatch is unchanged.
	public partial class UnitBuilderBotModuleCA : INotifyOtherProduction
	{
		void INotifyOtherProduction.UnitProducedByOther(Actor self, Actor producer, Actor produced, string productionType, TypeDictionary init)
		{
			F0McvProduced(producer, produced);
		}
	}
#endif
}
