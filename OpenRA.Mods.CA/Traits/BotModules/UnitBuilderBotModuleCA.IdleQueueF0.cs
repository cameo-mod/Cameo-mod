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

namespace OpenRA.Mods.CA.Traits
{
	// IDLE-QUEUE F0-reduced (IDLE_QUEUE_01_DESIGN_01 section F0, DESIGN_02 N2 and the mcv_paygo row; Orchestrator ruling 12-12). A DEV measurement: decision-log rows only,
	// no behaviour, no flag, no yaml. Every field and body here exists only with CAMEO_DEV_LOGGING; the hooks are [Conditional], so a release build drops the calls and
	// their arguments and compiles to the code before this commit. Observation only: nothing here is read by a production decision, nothing orders, nothing draws.
	//   (i)   the pick's no-candidate reason is split (IdleQueueF0CA.NoCandidateReason), see PickNone and F0CappedPick;
	//   (ii)  unit_queue_busy {queue, factory_id, type, ticks_empty_buildable, ticks_empty_nothing_buildable, ticks_busy, window, gate}, one row per unit queue at each
	//         state dump. The ticks are sampled at the bot visits (and at the dump): the ticks since a queue's last sample go to the state it shows now. No cash split
	//         (USER 12-12: no saving and no reserves). gate = the queue's last non-queued pick reason in the window, "none" when it had none;
	//   (iii) mcv_paygo {queue, factory_id, unit, start, finish}: the tick an MCV start was ordered in a queue and the tick the MCV entered the world
	//         (finish -1 = it left the queue without an MCV appearing; start -1 = an MCV appeared with no start seen).
	public partial class UnitBuilderBotModuleCA
	{
#if CAMEO_DEV_LOGGING
		// The bot visits closer than this are not sampled again (the dump always samples).
		const int F0SampleMinTicks = 10;

		sealed class F0QueueTally
		{
			public int LastTick;
			public int Busy;
			public int EmptyBuildable;
			public int EmptyNothingBuildable;
			public string Gate;
		}

		sealed class F0McvStart
		{
			public ProductionQueue Queue;
			public string Unit;
			public int Start;
			public bool Missing;
		}

		readonly Dictionary<ProductionQueue, F0QueueTally> f0Tallies = new();
		readonly List<ProductionQueue> f0DumpQueues = [];
		readonly List<F0McvStart> f0McvStarts = [];
		int f0WindowStart = -1;
		int f0LastSample = -1;
		ISet<string> f0McvTypes;

		static readonly Comparison<ProductionQueue> F0ByFactory = (a, b) =>
		{
			var c = a.Actor.ActorID.CompareTo(b.Actor.ActorID);
			return c != 0 ? c : string.CompareOrdinal(a.Info.Type, b.Info.Type);
		};

		F0QueueTally F0TallyOf(ProductionQueue queue, int now)
		{
			if (!f0Tallies.TryGetValue(queue, out var tally))
				f0Tallies[queue] = tally = new F0QueueTally { LastTick = now };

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

		BotDecisionLine F0McvLine(int tick, ProductionQueue queue, string unit, int start, int finish) =>
			BotDecisionLine.Begin(IdleQueueF0CA.McvRowKind, tick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("queue", queue?.Info.Type)
				.Long("factory_id", queue == null ? -1L : queue.Actor.ActorID)
				.Str("unit", unit)
				.Int("start", start)
				.Int("finish", finish);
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

				var tally = F0TallyOf(queue, now);
				var elapsed = now - tally.LastTick;
				tally.LastTick = now;
				if (elapsed <= 0)
					continue;

				// the buildable list is asked only of an empty queue
				var hasItem = IdleQueueF0CA.HasAny(queue.AllQueued());
				var state = IdleQueueF0CA.Classify(hasItem, !hasItem && IdleQueueF0CA.HasAny(queue.BuildableItems()));
				if (state == IdleQueueF0CA.QueueState.Busy)
					tally.Busy += elapsed;
				else if (state == IdleQueueF0CA.QueueState.EmptyBuildable)
					tally.EmptyBuildable += elapsed;
				else
					tally.EmptyNothingBuildable += elapsed;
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

			F0TallyOf(queue, world.WorldTick).Gate = reason;
#endif
		}

		/// <summary>(i) A queue the item-aware cap holds as a whole is skipped before any roll: its pick reason is pool_empty:cappedout (change-only, like every no-unit pick).</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0CappedPick(ProductionQueue queue)
		{
#if CAMEO_DEV_LOGGING
			if (DecisionLogOn)
				NotePick(queue, IdleQueueF0CA.PoolEmptyCappedOut, null, 0, 0, false);
#endif
		}

		/// <summary>(iii) An MCV start was ordered in <paramref name="queue"/> (any of the three MCV start paths). Any other unit is ignored.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0McvStarted(ProductionQueue queue, string unit)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn || queue == null || !F0IsMcv(unit))
				return;

			f0McvStarts.Add(new F0McvStart { Queue = queue, Unit = unit, Start = world.WorldTick });
#endif
		}

		/// <summary>(iii) A unit of this player entered the world for the first time (RollUnitBuilt): an MCV closes the oldest open start of its type.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0McvBuilt(Actor a)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn || !F0IsMcv(a.Info.Name))
				return;

			F0McvStart open = null;
			for (var i = 0; i < f0McvStarts.Count; i++)
			{
				if (f0McvStarts[i].Unit != a.Info.Name)
					continue;

				open = f0McvStarts[i];
				f0McvStarts.RemoveAt(i);
				break;
			}

			decisionHub.Decisions.Commit(F0McvLine(world.WorldTick, open?.Queue, a.Info.Name, open?.Start ?? -1, world.WorldTick));
#endif
		}

		/// <summary>
		/// (ii) and (iii) at the state dump: one unit_queue_busy row per sampled queue (sorted by factory id, then queue type), the window reset, and every open MCV start
		/// whose MCV left its queue at two dumps in a row without appearing written with finish -1 (two dumps: an MCV that finishes on a dump tick enters the world later that tick).
		/// </summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void F0DescribeState(IBotDecisionSink sink, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			F0SampleQueues(true);
			var window = f0WindowStart < 0 ? 0 : tick - f0WindowStart;
			f0WindowStart = tick;
			var seat = DecisionSeat;

			f0DumpQueues.Clear();
			foreach (var queue in f0Tallies.Keys)
				f0DumpQueues.Add(queue);

			f0DumpQueues.Sort(F0ByFactory);
			foreach (var queue in f0DumpQueues)
			{
				var t = f0Tallies[queue];
				sink.Commit(BotDecisionLine.Begin(IdleQueueF0CA.BusyRowKind, tick, ModuleId)
					.Int("seat", seat)
					.Str("queue", queue.Info.Type)
					.Long("factory_id", queue.Actor.ActorID)
					.Str("type", queue.Actor.Info.Name)
					.Int("ticks_empty_buildable", t.EmptyBuildable)
					.Int("ticks_empty_nothing_buildable", t.EmptyNothingBuildable)
					.Int("ticks_busy", t.Busy)
					.Int("window", window)
					.Str("gate", t.Gate ?? IdleQueueF0CA.NoGate));

				t.Busy = 0;
				t.EmptyBuildable = 0;
				t.EmptyNothingBuildable = 0;
				t.Gate = null;

				// a destroyed or captured factory writes its last window once, then leaves
				if (queue.Actor.IsDead || queue.Actor.Owner != player)
					f0Tallies.Remove(queue);
			}

			for (var i = 0; i < f0McvStarts.Count;)
			{
				var open = f0McvStarts[i];
				var gone = open.Queue.Actor.IsDead || open.Queue.Actor.Owner != player || !F0QueueHolds(open.Queue, open.Unit);
				if (!gone || tick - open.Start <= McvOrderLatencyTicks)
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

				sink.Commit(F0McvLine(tick, open.Queue, open.Unit, open.Start, -1));
				f0McvStarts.RemoveAt(i);
			}
#endif
		}
	}
}
