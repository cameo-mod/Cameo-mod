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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>CRATE-RESERVE-01: what the crate pickup does this scan.</summary>
	public enum CrateMode
	{
		/// <summary>A yard stands (an MCV may exist): reserved crates are left alone, others are collected.</summary>
		Normal,

		/// <summary>No yard and no MCV: hunt every crate, one unit each, spare units search unexplored areas.</summary>
		Hunt,

		/// <summary>No yard but an MCV: the hunt is over, every unit escorts the MCV until it deploys.</summary>
		Escort,
	}

	// CRATE-RESERVE-01. Pure decisions, no state.
	public static class CrateReserveCA
	{
		/// <summary>No own construction yard and no own MCV: the bot needs an MCV from a crate (an allied yard does not count).</summary>
		public static bool NeedsMcv(int ownYards, int ownMcvs) => ownYards <= 0 && ownMcvs <= 0;

		public static CrateMode ModeFor(int ownYards, int ownMcvs) =>
			ownYards > 0 ? CrateMode.Normal : ownMcvs > 0 ? CrateMode.Escort : CrateMode.Hunt;

		/// <summary>A crate this many cells (or fewer) from a yard is reserved for the MCV chance.</summary>
		public static bool Reserved(int cellsToNearestYard, int radiusCells) => cellsToNearestYard <= radiusCells;

		/// <summary>Whether the crate may be collected: with no yard and no MCV every crate is hunted; otherwise only crates outside the reserve and outside known threat.</summary>
		public static bool Eligible(bool needMcv, bool reserved, bool threatened) => needMcv || (!reserved && !threatened);

		/// <summary>An escorting unit is re-ordered only when it has fallen farther than the radius behind the MCV.</summary>
		public static bool NeedsEscortOrder(int cellsFromMcv, int radiusCells) => cellsFromMcv > radiusCells;

		/// <summary>CR-002: the candidate targets each unit keeps in its pool. A pool that runs out is refilled, so this bounds the work per refill, not the result.</summary>
		public const int NearestTargetsPerUnit = 8;

		/// <summary>
		/// Greedy distinct assignment: the globally closest unassigned (unit, target) pair first, so every target gets at most one unit and every
		/// unit at most one target. Ties go to the lower unit index (the caller orders units cheapest first) then the lower target index.
		/// Returns (unit index, target index) pairs in the order they are picked.
		/// CR-002: this is the exact greedy for every nearestPerUnit. Each unit keeps a pool of its nearest free targets, in (distance, target)
		/// order, and offers its first free pool entry to one ordered set keyed by (distance, unit, target). The smallest offer is taken if its
		/// target is still free; otherwise that unit's pool is advanced (or refilled with its next nearest free targets) and offered again.
		/// Every target a unit could still pick is either in its pool or farther than the pool, so the offer is never above the unit's true best.
		/// </summary>
		public static List<(int Unit, int Target)> AssignDistinct(IReadOnlyList<(int X, int Y)> units, IReadOnlyList<(int X, int Y)> targets,
			int nearestPerUnit = NearestTargetsPerUnit)
		{
			var k = Math.Max(1, Math.Min(nearestPerUnit, targets.Count));
			var targetTaken = new bool[targets.Count];
			var pools = new List<(long D, int T)>[units.Count];
			var pos = new int[units.Count];
			var offers = new SortedSet<(long D, int U, int T)>();
			var result = new List<(int Unit, int Target)>();

			void Offer(int u)
			{
				while (true)
				{
					var pool = pools[u];
					while (pos[u] < pool.Count && targetTaken[pool[pos[u]].T])
						pos[u]++;

					if (pos[u] < pool.Count)
					{
						offers.Add((pool[pos[u]].D, u, pool[pos[u]].T));
						return;
					}

					// Every pooled target is taken: the next k nearest free targets become the pool.
					pool = NearestFree(units[u], targets, targetTaken, k);
					pools[u] = pool;
					pos[u] = 0;
					if (pool.Count == 0)
						return;
				}
			}

			for (var u = 0; u < units.Count; u++)
			{
				pools[u] = NearestFree(units[u], targets, targetTaken, k);
				Offer(u);
			}

			while (offers.Count > 0)
			{
				var min = offers.Min;
				offers.Remove(min);
				if (targetTaken[min.T])
				{
					Offer(min.U);
					continue;
				}

				targetTaken[min.T] = true;
				result.Add((min.U, min.T));
			}

			return result;
		}

		// The k nearest free targets of one unit, in (squared distance, target index) order. Targets are scanned in index order and an equal
		// distance never displaces an earlier entry, so ties keep the lower target index.
		static List<(long D, int T)> NearestFree(
			(int X, int Y) unit, IReadOnlyList<(int X, int Y)> targets, bool[] targetTaken, int k)
		{
			var near = new List<(long D, int T)>(Math.Min(k, targets.Count) + 1);
			for (var t = 0; t < targets.Count; t++)
			{
				if (targetTaken[t])
					continue;

				long dx = unit.X - targets[t].X;
				long dy = unit.Y - targets[t].Y;
				var d = dx * dx + dy * dy;
				if (near.Count == k && d >= near[k - 1].D)
					continue;

				var at = near.Count;
				while (at > 0 && near[at - 1].D > d)
					at--;

				near.Insert(at, (d, t));
				if (near.Count > k)
					near.RemoveAt(near.Count - 1);
			}

			return near;
		}
	}
}
