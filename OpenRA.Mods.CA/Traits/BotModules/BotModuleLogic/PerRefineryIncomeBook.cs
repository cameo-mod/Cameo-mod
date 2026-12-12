#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// One closed window of one refinery: the credited deliveries (count and value) and the zero callbacks, counted apart. There is no
	/// harvester-capacity field: the engine notification does not carry it, so none is logged.
	/// </summary>
	public readonly record struct PerRefineryWindow<TKey>(TKey Refinery, long WindowIndex, int Deliveries, long Value, int ZeroCallbacks);

	/// <summary>
	/// M8-0b G1: one <see cref="HarvestIncomeLedger"/> per refinery, fed from the recorder's INotifyResourceAccepted handler. The recorder is the ONE
	/// observer of the engine notification (AiEconomyHealthRecorderDev); this book is a roll-up it feeds, not a second observer.
	/// Pure and measurement-only. One delivery callback is one entry (the refinery argument is the key, so a delivery is never counted under two
	/// refineries). A zero callback (count 0 and value 0, as when storage is full) is counted apart and is not a delivery. Two deliveries in one tick
	/// are two entries. A window closes through <see cref="CloseWindows"/>, which appends at most one row per refinery per closed window; no
	/// allocation happens per callback once a refinery has its accumulator.
	/// </summary>
	public sealed class PerRefineryIncomeBook<TKey>
		where TKey : notnull
	{
		sealed class Accumulator
		{
			public long Window = -1;
			public int Deliveries;
			public long Value;
			public int ZeroCallbacks;

			public bool HasData => Deliveries > 0 || ZeroCallbacks > 0;

			public void Reset(long window)
			{
				Window = window;
				Deliveries = 0;
				Value = 0;
				ZeroCallbacks = 0;
			}
		}

		readonly int windowTicks;
		readonly Dictionary<TKey, HarvestIncomeLedger> ledgers = new();
		readonly Dictionary<TKey, Accumulator> windows = new();
		readonly List<PerRefineryWindow<TKey>> pending = new();
		long closedIndex = -1;

		public PerRefineryIncomeBook(int windowTicks)
		{
			if (windowTicks <= 0)
				throw new ArgumentOutOfRangeException(nameof(windowTicks));

			this.windowTicks = windowTicks;
		}

		/// <summary>Number of refineries with at least one credited delivery.</summary>
		public int Count => ledgers.Count;

		/// <summary>
		/// Records one delivery callback at <paramref name="refinery"/>. Returns the ledger entries it made: 1 for a delivery, 0 for a zero callback.
		/// A refused call (negative tick, value or count) returns 0 and changes nothing.
		/// </summary>
		public int AddDelivery(TKey refinery, long tick, long value, int count)
		{
			if (tick < 0 || value < 0 || count < 0)
				return 0;

			var index = tick / windowTicks;
			if (!windows.TryGetValue(refinery, out var acc))
			{
				acc = new Accumulator();
				windows[refinery] = acc;
			}

			if (acc.Window != index)
			{
				if (acc.HasData)
					pending.Add(Row(refinery, acc));

				acc.Reset(index);
			}

			if (count == 0 && value == 0)
			{
				acc.ZeroCallbacks++;
				return 0;
			}

			acc.Deliveries++;
			acc.Value += value;
			if (!ledgers.TryGetValue(refinery, out var ledger))
			{
				ledger = new HarvestIncomeLedger(windowTicks);
				ledgers[refinery] = ledger;
			}

			// The notification carries no capacity: capacity 0 makes the ledger weight 0 by definition.
			ledger.AddDelivery(tick, value, count, 0);
			return 1;
		}

		/// <summary>
		/// Appends the rows of the windows that closed before <paramref name="tick"/>'s window (one per refinery with data) to
		/// <paramref name="into"/>, and returns how many it appended. The caller owns and clears <paramref name="into"/>. The scan of the refineries
		/// runs only when the window index changes, so a call inside a window costs nothing.
		/// </summary>
		public int CloseWindows(long tick, List<PerRefineryWindow<TKey>> into)
		{
			var appended = 0;
			if (pending.Count > 0)
			{
				into.AddRange(pending);
				appended += pending.Count;
				pending.Clear();
			}

			var index = tick / windowTicks;
			if (index == closedIndex)
				return appended;

			closedIndex = index;
			foreach (var kv in windows)
			{
				var acc = kv.Value;
				if (acc.Window >= index || !acc.HasData)
					continue;

				into.Add(Row(kv.Key, acc));
				appended++;
				acc.Reset(-1);
			}

			return appended;
		}

		/// <summary>
		/// The credited value this refinery delivered over the retained windows at <paramref name="tick"/>. No weight skip: a zero-weight window
		/// still counts. 0 when the refinery has no delivery.
		/// </summary>
		public long DeliveredTotal(TKey refinery, long tick) =>
			ledgers.TryGetValue(refinery, out var ledger) ? ledger.DeliveredTotal(tick) : 0;

		/// <summary>The ledger of one refinery, or null when it has no credited delivery yet.</summary>
		public HarvestIncomeLedger LedgerOf(TKey refinery) =>
			ledgers.TryGetValue(refinery, out var ledger) ? ledger : null;

		public IEnumerable<TKey> Refineries => ledgers.Keys;

		static PerRefineryWindow<TKey> Row(TKey refinery, Accumulator acc) =>
			new(refinery, acc.Window, acc.Deliveries, acc.Value, acc.ZeroCallbacks);
	}
}
