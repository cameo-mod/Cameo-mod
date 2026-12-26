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
	/// <summary>
	/// CONSOLIDATE-03 P1 (a), Sol item 7: the ONE early-defence plan (named input EarlyDefence of BuildingPickArbiter). S4 (the anti-rush set) and the MODE-BIAS antirush
	/// profile read the same answer, so the set size can no longer drift between them. Memory: designer-early-defence-all-bots-2026-11-24 (every bot builds 2-3 anti-rush
	/// defences early; 11-26: the count and timing are learned per map, enemy and personality, 2-3 = the prior).
	/// P1 (b), row early_def_learn (EARLY_DEF_LEARN_01_DESIGN.md): the count = clamp(prior x M(map) x L, 0..CountMax), the start = the first production building + a learned
	/// offset (0..3000 ticks). M is a pure function of the shortest ground path between spawns (public map data, no omniscience); L is the 4-value learned aggregate
	/// (G x F_own x E_eff x S_obs)^(1/4), one table per personality. Until EARLY_RUSH_STATS_01 sets the reference distance and a learned snapshot exists, both are neutral
	/// (1000), so the row equals the prior exactly. The DEV learning step is EARLY-DEF-LEARN-01 step 2 (never in a release build, never reset).
	/// </summary>
	public static class EarlyDefencePlan
	{
		/// <summary>Neutral milli factor (x1.0).</summary>
		public const int Neutral = 1000;

		/// <summary>The latest learned start offset after the first production building, in ticks.</summary>
		public const int MaxStartOffsetTicks = 3000;

		/// <summary>EARLY-DEF-SET-01: the nearest reachable of the path distances (below 0 = unreachable); int.MaxValue = none is reachable.</summary>
		public static int NearestPath(IEnumerable<int> paths)
		{
			var best = int.MaxValue;
			foreach (var path in paths)
				if (path >= 0 && path < best)
					best = path;

			return best;
		}

		/// <summary>EARLY-DEF-SET-01: steps along the way from home to the cell the early defences face. A budget, not a learned value.</summary>
		public const int WayCells = 20;

		static readonly CVec[] WaySteps = [new(0, -1), new(1, 0), new(0, 1), new(-1, 0)];

		/// <summary>EARLY-DEF-SET-01: the cell up to <paramref name="cells"/> steps from home towards a start. <paramref name="stepsToStart"/> gives the steps from a cell
		/// to that start, below 0 = none. Null when home has no way.</summary>
		public static CPos? WayCell(CPos home, Func<CPos, int> stepsToStart, int cells)
		{
			var left = stepsToStart(home);
			var cell = home;
			for (var walked = 0; walked < cells && left > 0; walked++)
			{
				var moved = false;
				foreach (var step in WaySteps)
				{
					if (stepsToStart(cell + step) != left - 1)
						continue;

					cell += step;
					left--;
					moved = true;
					break;
				}

				if (!moved)
					break;
			}

			return cell == home ? null : cell;
		}

		/// <summary>EARLY-DEF-SET-01: the map distance in cells, the mean of the ground way and the map side. No ground way = the longest distance.</summary>
		public static int MapDistance(int pathCells, int sideCells, int farCells) =>
			pathCells == int.MaxValue ? farCells : (int)Math.Min(farCells, ((long)Math.Max(0, pathCells) + Math.Max(0, sideCells)) / 2);

		/// <summary>EARLY-DEF-SET-01: a value on the two straight lines near - mid - far, rounded to the nearest whole number and flat outside.</summary>
		public static int ByDistance(int distance, int near, int mid, int far, int atNear, int atMid, int atFar)
		{
			if (distance <= near)
				return atNear;

			if (distance >= far)
				return atFar;

			return distance <= mid
				? atNear + Rounded((long)(atMid - atNear) * (distance - near), mid - near)
				: atMid + Rounded((long)(atFar - atMid) * (distance - mid), far - mid);
		}

		static int Rounded(long value, int by) => by <= 0 ? 0 : (int)((value + (value >= 0 ? by / 2 : -by / 2)) / by);

		/// <summary>The early-defence count: the prior, AntiRushBaseMin..AntiRushBaseMax on the straight tier line (AntiRushCA.SetSize).</summary>
		public static int Count(int armyShareTargetPermille, int min, int max) => AntiRushCA.SetSize(armyShareTargetPermille, min, max);

		/// <summary>
		/// early_def_learn: the prior scaled by the map factor and the learned factor (milli, 1000 = neutral), rounded to the nearest whole defence and clamped to 0..<paramref name="countMax"/>.
		/// Neutral factors give the prior unchanged whenever the prior is inside the clamp.
		/// </summary>
		public static int LearnedCount(int prior, int mapMilli, int learnedMilli, int countMax)
		{
			var scaled = (long)Math.Max(0, prior) * Math.Max(0, mapMilli) * Math.Max(0, learnedMilli);
			var count = (scaled + 500_000L) / 1_000_000L;
			return (int)Math.Clamp(count, 0, Math.Max(0, countMax));
		}

		/// <summary>
		/// M(map): reference / path, in milli, clamped to 500..2000 (a short path = more defences). Unknown path or reference (0 or less) = neutral.
		/// </summary>
		public static int MapMilli(int pathCells, int referenceCells)
		{
			if (pathCells <= 0 || referenceCells <= 0)
				return Neutral;

			return (int)Math.Clamp((long)referenceCells * Neutral / pathCells, 500, 2000);
		}

		/// <summary>The learned start: open once a production building stands and <paramref name="offsetTicks"/> (clamped to 0..3000) have passed since it first stood.</summary>
		public static bool StartOpen(bool hasProduction, int firstProductionTick, int now, int offsetTicks)
		{
			if (!hasProduction)
				return false;

			var offset = Math.Clamp(offsetTicks, 0, MaxStartOffsetTicks);
			return offset == 0 || (firstProductionTick >= 0 && now - firstProductionTick >= offset);
		}

		/// <summary>Whether the set is wanted now: a production building stands and fewer ground defences than <paramref name="count"/> are owned or queued (AntiRushCA.Wants).</summary>
		public static bool Wanted(bool hasProduction, int groundDefencesOwnedOrQueued, int count) => AntiRushCA.Wants(hasProduction, groundDefencesOwnedOrQueued, count);

		/// <summary>
		/// DEF-RATIO-PERS-01 with audit A4 (user 11-26 P07; Orchestrator 11-27): the ONE early-defence waiver. While it holds, an S4 start is exempt from RATIO-2X.
		/// It holds while EITHER leg is open (rulebook line 50, Orchestrator ruling (b)): the count leg while <paramref name="have"/> is below <paramref name="count"/>, and the tick leg while fewer than <paramref name="waiverTicks"/> have passed since the
		/// first production building stood (<paramref name="firstProductionTick"/>, -1 = none yet). The AF2 cap and the per-type limits are not part of the waiver.
		/// </summary>
		public static bool WaiverActive(int have, int count, int firstProductionTick, int now, int waiverTicks)
		{
			var countOpen = have < count;
			var tickOpen = firstProductionTick >= 0 && now - firstProductionTick < Math.Max(0, waiverTicks);
			return countOpen || tickOpen; // TODO(B3): the 3000-tick waiver prior is a placeholder until the B3 timing value is located. TODO: map size and nearest-opponent distance as learned context (LA02 integration).
		}
	}
}
