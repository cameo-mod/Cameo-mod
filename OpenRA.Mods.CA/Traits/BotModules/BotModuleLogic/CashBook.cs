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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// CASH-ONE-01 S0: the per-tick unpaid-commitment book, one per player (a player-actor trait; instance state only, no statics, and nothing read from the
	/// player or the player index at construction). Today three modules each scan the player's queues for the same figure (UnitBuilder's unpaid scan, its upgrade
	/// gate, ArmyFirst's Committed); S2 moves them onto <see cref="CashBookCore"/>. S0 adds no caller.
	/// </summary>
	[TraitLocation(SystemActors.Player)]
	[Desc("The per-tick book of unpaid queue commitments of one player (CASH-ONE-01). No behaviour of its own.")]
	public class CashBookInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new CashBook(init.Self); }
	}

	public class CashBook
	{
		readonly Actor self;
		readonly CashBookCore core = new();

		public CashBook(Actor self)
		{
			this.self = self;
		}

		/// <summary>Cash the player's queued items have not paid yet, for the scope <paramref name="key"/> (the caller's exclusion predicate; one key always carries one predicate). One scan per key per world tick.</summary>
		public long Unpaid(string key, Func<string, bool> exclude) =>
			core.Unpaid(self.World.WorldTick, key, () => SpendCommitmentsCA.UnpaidQueued(self.World, self.Owner, exclude));

		/// <summary>Orders any module admitted in this tick; they enter a queue (and so <see cref="Unpaid"/>) from the next tick.</summary>
		public void NoteOrdered(long cost) => core.NoteOrdered(self.World.WorldTick, cost);

		/// <summary>The cost of the orders noted in this tick.</summary>
		public long OrderedThisTick => core.OrderedIn(self.World.WorldTick);
	}

	/// <summary>The pure core of <see cref="CashBook"/>: a tick-keyed cache of scan results and the orders noted in the current tick. No engine state, no RNG.</summary>
	public sealed class CashBookCore
	{
		readonly Dictionary<string, (int Tick, long Value)> scans = new();
		int orderedTick = int.MinValue;
		long ordered;

		/// <summary>The scan result for <paramref name="key"/> at <paramref name="tick"/>: the scan runs once per key per tick, later asks in the same tick read the cached figure.</summary>
		public long Unpaid(int tick, string key, Func<long> scan)
		{
			if (scans.TryGetValue(key, out var hit) && hit.Tick == tick)
				return hit.Value;

			var value = scan();
			scans[key] = (tick, value);
			return value;
		}

		/// <summary>Adds an admitted order's cost to this tick's total; the first note of a new tick starts from zero.</summary>
		public void NoteOrdered(int tick, long cost)
		{
			if (orderedTick != tick)
			{
				orderedTick = tick;
				ordered = 0;
			}

			ordered += cost;
		}

		/// <summary>The orders noted in <paramref name="tick"/> (0 for any other tick).</summary>
		public long OrderedIn(int tick) => orderedTick == tick ? ordered : 0;
	}
}
