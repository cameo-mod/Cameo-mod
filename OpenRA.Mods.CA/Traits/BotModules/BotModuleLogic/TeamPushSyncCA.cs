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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>TEAM-PUSH-SYNC-01: the World-free rules of the team's call, push barrier and shared start.</summary>
	public static class TeamPushSyncCA
	{
		public enum Verdict { Go, Wait, Cancel }

		public enum Step { None, Prepare, Start, Expired }

		/// <summary>Enough of the seat's committed units stand at the rally. A seat with nothing committed is ready.</summary>
		public static bool SeatReady(int committed, int arrived, int percent) => committed <= 0 || (long)arrived * 100 >= (long)committed * percent;

		/// <summary>
		/// The barrier waits for this seat: its units are still walking, or it has joinable units and has not offered all of them the call yet. This holds on every check, so a seat that
		/// was skipped is not forgotten. After the acknowledgement new pool units are new production and belong to the next batch.
		/// </summary>
		public static bool WaitsFor(bool defending, bool ready, bool acknowledged, int joinable) => !defending && (!ready || (!acknowledged && joinable > 0));

		/// <summary>
		/// The next units to offer the call: up to <paramref name="budget"/> that were not offered yet. True = the whole pool has been offered (the seat may acknowledge).
		/// </summary>
		public static bool NextBatch<T>(IEnumerable<T> pool, Func<T, uint> idOf, HashSet<uint> offered, int budget, List<T> batch)
		{
			foreach (var unit in pool)
			{
				var id = idOf(unit);
				if (offered.Contains(id))
					continue;

				if (batch.Count >= Math.Max(1, budget))
					return false;

				offered.Add(id);
				batch.Add(unit);
			}

			return true;
		}

		/// <summary>
		/// The squared radius, in cells, that counts as standing at the rally: the arrival radius, or room for the whole team's blob (two cells a unit), whichever is larger.
		/// With the fixed radius alone the edge of a large blob would never arrive.
		/// </summary>
		public static int RallyRadiusSquared(int arriveCells, int blobUnits) => Math.Max(arriveCells * arriveCells, 2 * Math.Max(0, blobUnits));

		/// <summary>The tick the barrier gives up. An order that is not held for the push bar has an age limit, so the barrier ends one team check before it.</summary>
		public static int Deadline(int openTick, int barrierTicks, int issueTick, int orderMaxTicks, int checkTicks, bool ageLimited)
		{
			var deadline = openTick + Math.Max(0, barrierTicks);
			return ageLimited ? Math.Min(deadline, issueTick + orderMaxTicks - checkTicks) : deadline;
		}

		/// <summary>Go when nobody is waited for and the arrived wave is strong enough; else wait to the deadline; then go without the late units, or cancel a wave that is too weak.</summary>
		public static Verdict Decide(int now, int deadline, int waitedSeats, bool strong)
		{
			if (waitedSeats <= 0 && strong)
				return Verdict.Go;

			if (now < deadline)
				return Verdict.Wait;

			return strong ? Verdict.Go : Verdict.Cancel;
		}

		/// <summary>The most ticks an order waits in the bot's queue: ModularBot holds at most 512 orders and sends at least a fifth of them, rounded up, on every tick.</summary>
		public const int QueueDrainTicks = 24;

		/// <summary>No unit is sent to the shared start later than this many ticks after the start tick (Orchestrator, 2026-12-22).</summary>
		public const int MaxStartDelayTicks = 25;

		/// <summary>How late a seat may still queue its start, so that even a full order queue sends it within <see cref="MaxStartDelayTicks"/>.</summary>
		public const int LateStartTicks = MaxStartDelayTicks - QueueDrainTicks;

		/// <summary>
		/// What a seat does on this world tick for a pushed order. It is asked every tick, so Start is the start tick itself. Expired = the module was disabled over the start:
		/// the seat does not start alone, its units go back to the pool.
		/// </summary>
		public static Step StepAt(int now, int epochTick, int maxLateTicks) =>
			epochTick < 0 ? Step.None : now < epochTick ? Step.Prepare : now - epochTick <= maxLateTicks ? Step.Start : Step.Expired;

		/// <summary>
		/// A squad that kept members on another duty over the start may follow the push later: only in a seat that started, and only at wave size or for an all-in order. A seat that
		/// missed the start never sends the old wave.
		/// </summary>
		public static bool MayFollow(bool seatStarted, bool allIn, bool waveSized) => seatStarted && (allIn || waveSized);

		/// <summary>How many squads to prepare on this tick so that all of them are ready before the start tick, however many there are.</summary>
		public static int SliceSize(int remaining, int ticksLeft) =>
			remaining <= 0 ? 0 : ticksLeft <= 1 ? remaining : (remaining + ticksLeft - 1) / ticksLeft;

		/// <summary>
		/// The team push may call, take or start a unit that holds this duty: no live duty, or one of the push's own rank or below. It has no exception for an all-in order or a
		/// guard lend (a lent unit joins its order through the gather merge, and holds TeamPush from then on).
		/// </summary>
		public static bool MayOrder(ArmyDuty holder, bool holderCore, bool holderStale) =>
			holderStale || holder == ArmyDuty.None || DutyArbiter.EffectiveRank(holder, holderCore) >= ArmyDutyLedger.Rank(ArmyDuty.TeamPush);
	}
}
