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
using System.Collections.Frozen;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// CASH-ONE-01 S2: which queues' unpaid commitments a figure counts. A fixed set (Orchestrator N1): each scope maps to exactly one exclusion, so two callers of the
	/// same scope can never read different figures. All = every queue; ExclUpgrades = without the upgrade service queues (PROD-FIX-01 F-A); ExclBase = without the
	/// building and defence queues (UNIT-MIX-01 X5); ExclUpgradesAndBase = both.
	/// </summary>
	public enum CashScope { All = 0, ExclUpgrades = 1, ExclBase = 2, ExclUpgradesAndBase = 3 }

	[TraitLocation(SystemActors.Player)]
	[Desc("The per-tick book of unpaid queue commitments of one player (CASH-ONE-01). No behaviour of its own.")]
	public class CashBookInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new CashBook(init.Self); }
	}

	/// <summary>
	/// CASH-ONE-01: the per-tick unpaid-commitment book, one per player (a player-actor trait; instance state only, no statics, and nothing read from the player or the
	/// player index at construction). One scan per scope per world tick, shared by every module that asks (UnitBuilder's unit figure and upgrade gate, ArmyFirst's
	/// Committed). The scan delegates are built once (no allocation per ask, hit or miss; Orchestrator N2).
	/// </summary>
	public class CashBook
	{
		readonly Actor self;
		readonly CashBookCore core = new(4);
		readonly Func<string, bool> excludesUpgrades;
		readonly Func<string, bool> excludesBase;
		readonly Func<string, bool> excludesBoth;
		readonly Func<long>[] scans;

		string[] upgradeQueues = Array.Empty<string>();
		FrozenSet<string> buildingQueues = FrozenSet<string>.Empty;
		FrozenSet<string> defenceQueues = FrozenSet<string>.Empty;

		public CashBook(Actor self)
		{
			this.self = self;
			excludesUpgrades = t => Array.IndexOf(upgradeQueues, t) >= 0;
			excludesBase = t => buildingQueues.Contains(t) || defenceQueues.Contains(t);
			excludesBoth = t => excludesUpgrades(t) || excludesBase(t);
			scans =
			[
				() => SpendCommitmentsCA.UnpaidQueued(self.World, self.Owner),
				() => SpendCommitmentsCA.UnpaidQueued(self.World, self.Owner, excludesUpgrades),
				() => SpendCommitmentsCA.UnpaidQueued(self.World, self.Owner, excludesBase),
				() => SpendCommitmentsCA.UnpaidQueued(self.World, self.Owner, excludesBoth),
			];
		}

		/// <summary>
		/// The queue types the exclusions name: the upgrade service queues and the base builder's building and defence queues (from the unit builder's and base builder's Info; they are
		/// per-bot constants). Re-passing the same references costs nothing; a change drops the cached figures.
		/// </summary>
		public void Configure(string[] upgradeServiceQueues, FrozenSet<string> buildingQueueTypes, FrozenSet<string> defenceQueueTypes)
		{
			upgradeServiceQueues ??= Array.Empty<string>();
			buildingQueueTypes ??= FrozenSet<string>.Empty;
			defenceQueueTypes ??= FrozenSet<string>.Empty;
			if (ReferenceEquals(upgradeQueues, upgradeServiceQueues) && ReferenceEquals(buildingQueues, buildingQueueTypes) && ReferenceEquals(defenceQueues, defenceQueueTypes))
				return;

			upgradeQueues = upgradeServiceQueues;
			buildingQueues = buildingQueueTypes;
			defenceQueues = defenceQueueTypes;
			core.Reset();
		}

		/// <summary>Cash the player's queued items have not paid yet, for <paramref name="scope"/>. One scan per scope per world tick.</summary>
		public long Unpaid(CashScope scope) => core.Unpaid(self.World.WorldTick, (int)scope, scans[(int)scope]);

		/// <summary>The same figure scanned now, uncached (the DEV cash ledger row's cache check).</summary>
		public long UnpaidFresh(CashScope scope) => scans[(int)scope]();

		/// <summary>Orders any module admitted in this tick; they enter a queue (and so <see cref="Unpaid"/>) from the next tick.</summary>
		public void NoteOrdered(long cost) => core.NoteOrdered(self.World.WorldTick, cost);

		/// <summary>The cost of the orders noted in this tick.</summary>
		public long OrderedThisTick => core.OrderedIn(self.World.WorldTick);

#if CAMEO_DEV_LOGGING
		SpendShadow shadowOwner;

		internal SpendShadow ShadowOwner => shadowOwner ??= new SpendShadow(self, this);

		public void NoteSpendShadowPlug(object instance, ProductionQueue queue, ActorInfo actor)
		{
			if (SpendShadow.For(self.Owner) is { } shadow)
				shadow.Started(instance, "upgrades", "plug_spawner", queue, actor, queue.GetProductionCost(actor), SpendLanes.Tech, SpendLane.Tech);
		}

		internal long ReadSpendShadowUnpaid(int tick, int maxAge) => core.ReadLast((int)CashScope.All, tick, maxAge);
#endif
	}

	/// <summary>The pure core of <see cref="CashBook"/>: a tick-keyed cache of scan results by slot and the orders noted in the current tick. No engine state, no RNG, no allocation per ask.</summary>
	public sealed class CashBookCore
	{
		readonly int[] scanTicks;
		readonly long[] scanValues;
		int orderedTick = int.MinValue;
		long ordered;

		public CashBookCore(int slots)
		{
			scanTicks = new int[slots];
			scanValues = new long[slots];
			Reset();
		}

		/// <summary>Drops every cached figure.</summary>
		public void Reset() => Array.Fill(scanTicks, int.MinValue);

		/// <summary>The figure of <paramref name="slot"/> at <paramref name="tick"/>: the scan runs once per slot per tick, later asks in the same tick read the cached figure. The scan delegate is built by the caller once; a hit never touches it.</summary>
		public long Unpaid(int tick, int slot, Func<long> scan)
		{
			if (scanTicks[slot] == tick)
				return scanValues[slot];

			var value = scan();
			scanTicks[slot] = tick;
			scanValues[slot] = value;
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

#if CAMEO_DEV_LOGGING
		internal long ReadLast(int slot, int tick, int maxAge) => (long)tick - scanTicks[slot] <= maxAge ? scanValues[slot] : -1;
#endif
	}
}
