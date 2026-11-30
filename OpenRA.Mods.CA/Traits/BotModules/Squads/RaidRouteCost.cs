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

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>The class of a cell for the raid route penalty: the map-edge band is the cheapest, then unexplored (fog), then explored open ground.</summary>
	public enum RaidCellClass
	{
		Edge,
		Unknown,
		Open,
	}

	/// <summary>
	/// The additive route penalty of the small-squad raid (RAID-ROUTE-01 design note, section 2.3). The engine ADDS the custom cost to the cell's own cost (DensePathGraph: cellCost += customCost(cell)),
	/// so this is a penalty, always an integer >= 0, never a multiplier below 1. Pure and integer only: inputs are numbers that the caller read from the player's own observation tables and from public terrain
	/// (never an actor the player cannot see), so the result is a function of those numbers alone. No simulation access, no random source, no clock, no actor type.
	/// <para>A penalty is charged per CELL entered, not per unit of distance: a diagonal step enters one cell and pays the same penalty as a straight step although the engine's own step cost
	/// of a diagonal is larger. <c>stepCost</c> is the straight step cost B, so the relative weight of the penalty on a diagonal is slightly lower; it is not corrected (same cells, same ordering of lanes).</para>
	/// </summary>
	public static class RaidRouteCost
	{
		/// <summary>The threat ratio is capped at 4 (milli: 4000): a cell next to four times the squad's value costs no more than a cell next to forty times.</summary>
		public const int ThreatRatioCapMilli = 4000;

		/// <summary>True when the cell is within <paramref name="band"/> cells of the map bounds (inclusive-exclusive rectangle: left/top inclusive, right/bottom exclusive).</summary>
		public static bool InEdgeBand(int x, int y, int left, int top, int right, int bottom, int band)
		{
			if (band <= 0)
				return false;

			var d = Math.Min(Math.Min(x - left, right - 1 - x), Math.Min(y - top, bottom - 1 - y));
			return d < band;
		}

		/// <summary>The class of a cell: the edge band wins (cheapest, even if unexplored), else explored = Open, else Unknown.</summary>
		public static RaidCellClass Class(bool inEdgeBand, bool explored) => inEdgeBand ? RaidCellClass.Edge : explored ? RaidCellClass.Open : RaidCellClass.Unknown;

		/// <summary>The observed threat near a cell relative to the squad's own value, milli, capped at <see cref="ThreatRatioCapMilli"/>. A non-positive threat is 0; a non-positive own value counts as 1.</summary>
		public static int ThreatRatioMilli(long observedThreat, long ownValue)
		{
			if (observedThreat <= 0)
				return 0;

			var ratio = observedThreat * 1000 / Math.Max(1, ownValue);
			return (int)Math.Min(ratio, ThreatRatioCapMilli);
		}

		/// <summary>
		/// The penalty of one cell, in cost units (an int >= 0): B x (class penalty + p_threat x threat ratio), rounded half up. <paramref name="stepCost"/> = B, the engine's step cost of the squad's locomotor on the
		/// cheapest legal terrain. The edge class adds 0; negative inputs count as 0, so no key value can produce a negative penalty.
		/// </summary>
		public static int Penalty(RaidCellClass cls, int threatRatioMilli, int stepCost, int pOpenMilli, int pUnknownMilli, int pThreatMilli)
		{
			// The inputs are clamped to a generous bound so the product below cannot overflow a long whatever a key holds (Fable review 3891d101, nit 11): 1e6 x (1e5 x 1000 + 1e5 x 4000) = 5e14.
			var b = (long)Math.Clamp(stepCost, 0, 1_000_000);
			var classMilli = cls switch
			{
				RaidCellClass.Edge => 0L,
				RaidCellClass.Unknown => Math.Clamp(pUnknownMilli, 0, 100_000),
				_ => Math.Clamp(pOpenMilli, 0, 100_000),
			};

			var ratio = Math.Clamp(threatRatioMilli, 0, ThreatRatioCapMilli);

			// B x (classMilli/1000 + pThreatMilli/1000 x ratio/1000), as one integer division with half-up rounding.
			var numerator = b * ((classMilli * 1000) + ((long)Math.Clamp(pThreatMilli, 0, 100_000) * ratio));
			var cost = (numerator + 500_000) / 1_000_000;
			return (int)Math.Min(cost, int.MaxValue);
		}

		/// <summary>
		/// The trip ratio of a found path, milli: (base + penalties) / base, where <paramref name="baseCost"/> is the sum of the UNPENALIZED step costs along the returned path (the caller walks the cells with
		/// penalty 0; there is no second search) and <paramref name="penaltySum"/> the sum of the penalties along it. A non-positive base is not a valid path: int.MaxValue, which no budget admits.
		/// </summary>
		public static int TripRatioMilli(long baseCost, long penaltySum)
		{
			if (baseCost <= 0)
				return int.MaxValue;

			var ratio = (baseCost + Math.Max(0, penaltySum)) * 1000 / baseCost;
			return (int)Math.Min(ratio, int.MaxValue);
		}

		/// <summary>True when the trip ratio is within the budget (both milli).</summary>
		public static bool WithinBudget(int tripRatioMilli, int tripBudgetMilli) => tripRatioMilli <= tripBudgetMilli;
	}
}
