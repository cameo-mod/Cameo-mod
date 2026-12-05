#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-DECISION-LOG-01 lease_conflict limiter (review fix round 3). A conflict is counted per unit under one lease identity
	/// (<c>BotLease.Serial</c>, one per claim) and per (issuer, verdict). The count is emitted at the first conflict, then at every
	/// <see cref="Every"/>-th repeat, and at most <see cref="PerTick"/> records leave in one world tick.
	/// A new claim has a new serial, so a same-tick release and reclaim starts the count again. <see cref="Forget"/> ends a tally the
	/// moment an order finds its unit unclaimed. <see cref="Reconcile"/> runs on the bot's own clock every <see cref="SweepTicks"/>
	/// ticks, whether or not a conflict arrived, and drops every tally whose unit no longer holds that serial (ended, reclaimed, dead).
	/// Pure bookkeeping: the game objects are only passed through, never read here.
	/// </summary>
	internal sealed class LeaseConflictLimiter<TUnit> where TUnit : class
	{
		public const int Every = 50;
		public const int PerTick = 4;
		public const int SweepTicks = 600;

		sealed class Tally
		{
			public readonly TUnit Unit;
			public readonly long Serial;
			public readonly Dictionary<(string Issuer, BotOrderVerdict Verdict), int> Counts = new();

			public Tally(TUnit unit, long serial)
			{
				Unit = unit;
				Serial = serial;
			}
		}

		readonly Dictionary<long, Tally> tallies = new();
		int tick = -1;
		int recordedThisTick;
		int lastReconcile = -1;

		/// <summary>The number of units with a live tally (for tests and the cheap empty check at the call site).</summary>
		public int Tracked => tallies.Count;

		/// <summary>Counts one conflict under lease <paramref name="leaseSerial"/>. Returns true when the record should be written, with the running count.</summary>
		public bool TryRecord(int now, long unitId, TUnit unit, long leaseSerial, string issuer, BotOrderVerdict verdict, out int count)
		{
			if (now != tick)
			{
				tick = now;
				recordedThisTick = 0;
			}

			if (!tallies.TryGetValue(unitId, out var tally) || tally.Serial != leaseSerial)
				tallies[unitId] = tally = new Tally(unit, leaseSerial);

			var key = (issuer, verdict);
			count = tally.Counts.GetValueOrDefault(key) + 1;
			tally.Counts[key] = count;
			if (count != 1 && count % Every != 0)
				return false;

			if (recordedThisTick >= PerTick)
				return false;

			recordedThisTick++;
			return true;
		}

		/// <summary>
		/// The bot's own clock, independent of conflict arrival: once every <see cref="SweepTicks"/> ticks, drop each tally whose unit
		/// no longer holds the same lease serial. <paramref name="currentSerial"/> returns the unit's live serial, or null when it has
		/// no live lease or is dead. Bounded: one pass over the tallies, which exist only for units that have conflicted.
		/// </summary>
		public void Reconcile(int now, Func<TUnit, long?> currentSerial)
		{
			if (lastReconcile >= 0 && now - lastReconcile < SweepTicks)
				return;

			lastReconcile = now;
			foreach (var id in tallies.Where(kv => currentSerial(kv.Value.Unit) != kv.Value.Serial).Select(kv => kv.Key).ToList())
				tallies.Remove(id);
		}

		/// <summary>The unit's lease ended and an order found it unclaimed: its tally ends at once.</summary>
		public void Forget(long unitId) => tallies.Remove(unitId);
	}
}
