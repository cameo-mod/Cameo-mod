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
	/// M8-0b G1: one <see cref="HarvestIncomeLedger"/> per refinery, fed from the engine's INotifyResourceAccepted (Refinery.cs:85-90).
	/// Pure and measurement-only. One delivery is one entry in one ledger: the refinery argument is the key, so a delivery is never
	/// counted under more than one refinery. The notification carries no harvester capacity, so the ledger's weight stays 0 (the row says so).
	/// </summary>
	public sealed class PerRefineryIncomeBook<TKey>
		where TKey : notnull
	{
		readonly int windowTicks;
		readonly Dictionary<TKey, HarvestIncomeLedger> ledgers = new();

		public PerRefineryIncomeBook(int windowTicks)
		{
			if (windowTicks <= 0)
				throw new ArgumentOutOfRangeException(nameof(windowTicks));

			this.windowTicks = windowTicks;
		}

		/// <summary>Number of refineries with at least one delivery.</summary>
		public int Count => ledgers.Count;

		/// <summary>Records one credited delivery at <paramref name="refinery"/>. Returns the number of ledger entries it touched (always 1).</summary>
		public int AddDelivery(TKey refinery, long tick, long value, int count)
		{
			if (!ledgers.TryGetValue(refinery, out var ledger))
			{
				ledger = new HarvestIncomeLedger(windowTicks);
				ledgers[refinery] = ledger;
			}

			// Capacity is not known from the notification: capacity 0 makes the weight 0 by definition.
			ledger.AddDelivery(tick, value, count, 0);
			return 1;
		}

		/// <summary>The ledger of one refinery, or null when it has no delivery yet.</summary>
		public HarvestIncomeLedger LedgerOf(TKey refinery) =>
			ledgers.TryGetValue(refinery, out var ledger) ? ledger : null;

		public IEnumerable<TKey> Refineries => ledgers.Keys;
	}
}
