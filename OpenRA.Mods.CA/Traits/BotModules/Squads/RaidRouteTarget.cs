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

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>One OBSERVED raid candidate: the caller builds it from the player's own observation tables only. <c>Id</c> is the candidate's stable id (the tie-break), <c>Value</c> its cost, <c>Defence</c> the remembered defence value around it.</summary>
	public readonly record struct RaidRouteCandidate(int Id, long Value, long Defence, int DistanceCells, bool IsPower);

	/// <summary>
	/// The pre-rank of raid candidates (RAID-ROUTE-01 design note, section 2.4): value over remembered defence, discounted by the straight-line distance, with NO path search. The path search then runs
	/// for the best candidate only, at most <see cref="MaxSearchesPerPlan"/> per plan. Ties break by a fixed deterministic key (distance, then id of the observed candidate): never by actor presence.
	/// </summary>
	public static class RaidRouteTarget
	{
		/// <summary>The most path searches one plan may run (a fixed performance bound, like a safety clamp, not a behaviour threshold): the best candidate, then the next if the best is over the trip budget.</summary>
		public const int MaxSearchesPerPlan = 2;

		/// <summary>The defence value that no candidate is below: a candidate with no remembered defence divides by this, so the score is finite.</summary>
		public const int DefenceEpsilon = 100;

		/// <summary>
		/// The distance at which the score halves, derived from the PUBLIC map size only (half the longer side, at least 1): a derived scale, not a behaviour threshold, so it has no key. The caller (S3) passes this value
		/// as <c>scaleCells</c>.
		/// </summary>
		public static int ScaleFromMap(int mapWidthCells, int mapHeightCells) => Math.Max(1, Math.Max(mapWidthCells, mapHeightCells) / 2);

		/// <summary>
		/// The score, milli: <c>value x weight / (defence + epsilon)</c>, discounted by <c>1 / (1 + distance / scaleCells)</c> so that a far candidate ranks below a near one of the same ratio. Higher is better.
		/// This is the DIVISION form and AMENDS design note section 2.4 ("minus a straight-line distance term"): a subtracted term would need a second unit-bearing weight against the value ratio, while the discount
		/// has only the map-derived scale (<see cref="ScaleFromMap"/>) and stays non-negative (Fable review 3891d101, finding 4; the note is amended in its next revision).
		/// <paramref name="scaleCells"/> is the distance at which the score halves (&lt;= 0 counts as 1).
		/// </summary>
		public static long ScoreMilli(RaidRouteCandidate c, int weightMilli, int scaleCells)
		{
			var scale = Math.Max(1, scaleCells);
			var ratioMilli = Math.Max(0, c.Value) * Math.Max(0, weightMilli) / (Math.Max(0, c.Defence) + DefenceEpsilon);
			return ratioMilli * scale / (scale + Math.Max(0, c.DistanceCells));
		}

		/// <summary>The candidates ordered best first: score descending, then distance ascending, then id ascending. The input list is not changed.</summary>
		public static List<RaidRouteCandidate> PreRank(IReadOnlyList<RaidRouteCandidate> candidates, int harvesterWeightMilli, int powerWeightMilli, int scaleCells)
		{
			var list = new List<RaidRouteCandidate>(candidates ?? Array.Empty<RaidRouteCandidate>());
			list.Sort((a, b) =>
			{
				var sa = ScoreMilli(a, a.IsPower ? powerWeightMilli : harvesterWeightMilli, scaleCells);
				var sb = ScoreMilli(b, b.IsPower ? powerWeightMilli : harvesterWeightMilli, scaleCells);
				var c = sb.CompareTo(sa);
				if (c != 0)
					return c;

				c = a.DistanceCells.CompareTo(b.DistanceCells);
				return c != 0 ? c : a.Id.CompareTo(b.Id);
			});

			return list;
		}
	}
}
