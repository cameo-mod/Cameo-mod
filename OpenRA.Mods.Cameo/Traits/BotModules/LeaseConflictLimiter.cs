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
	/// BOT-DECISION-LOG-01 (review fix round 2): decides which lease_conflict anomaly records reach the shared sink. A conflict is
	/// counted per unit under one lease identity (its holder and claim tick) and per (issuer, verdict). The count is emitted at the
	/// first conflict, then at every <see cref="Every"/>-th repeat, and at most <see cref="PerTick"/> records leave in one world tick.
	/// A new holder or claim starts the count again; <see cref="Forget"/> ends it when the lease ends; a sweep every
	/// <see cref="SweepTicks"/> ticks drops the tallies of units that are no longer live. Pure bookkeeping: no game objects are read here.
	/// </summary>
	internal sealed class LeaseConflictLimiter<TUnit> where TUnit : class
	{
		public const int Every = 50;
		public const int PerTick = 4;
		public const int SweepTicks = 600;

		sealed class Tally
		{
			public readonly TUnit Unit;
			public readonly int AcquiredTick;
			public readonly string Holder;
			public readonly Dictionary<(string Issuer, BotOrderVerdict Verdict), int> Counts = new();

			public Tally(TUnit unit, int acquiredTick, string holder)
			{
				Unit = unit;
				AcquiredTick = acquiredTick;
				Holder = holder;
			}
		}

		readonly Dictionary<long, Tally> tallies = new();
		int tick = -1;
		int recordedThisTick;

		/// <summary>The number of units with a live tally (for tests and the cheap empty check at the call site).</summary>
		public int Tracked => tallies.Count;

		/// <summary>Counts one conflict. Returns true when the record should be written, with the running count for it.</summary>
		public bool TryRecord(int now, long unitId, TUnit unit, int acquiredTick, string holder, string issuer, BotOrderVerdict verdict,
			Func<TUnit, bool> isLive, out int count)
		{
			if (now != tick)
			{
				tick = now;
				recordedThisTick = 0;
				if (now % SweepTicks == 0)
					foreach (var id in tallies.Where(kv => !isLive(kv.Value.Unit)).Select(kv => kv.Key).ToList())
						tallies.Remove(id);
			}

			if (!tallies.TryGetValue(unitId, out var tally) || tally.AcquiredTick != acquiredTick || tally.Holder != holder)
				tallies[unitId] = tally = new Tally(unit, acquiredTick, holder);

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

		/// <summary>The unit's lease ended (an order found it unclaimed): its tally ends with it.</summary>
		public void Forget(long unitId) => tallies.Remove(unitId);
	}
}
