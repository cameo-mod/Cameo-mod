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
	/// <summary>
	/// TEAM-CLUSTER-01 early slice (tc_need_cap; design TEAM_CLUSTER_DESIGN_01.md section 6): a team wave is as big as its target needs,
	/// not as big as the team's whole free army. The cap is the need of the target times a margin, never under the wave bar. The members
	/// are filled nearest first; each sends only its allotted part of its free pool and the rest stays home. Pure, integer math only.
	/// A target whose need is not known (nothing remembered there) is capped by the wave bar times the margin: once the combined army
	/// reaches the minimum it attacks, with that much and no more (Orchestrator ruling 2026-11-28).
	/// </summary>
	public static class WaveNeedCap
	{
		public const int MinMarginPermille = 800;
		public const int MaxMarginPermille = 3000;

		/// <summary>
		/// The value the team commits to the target: the larger of need and wave bar, times the margin (rounded up), so the bar is never
		/// undershot. 0 = not capped (neither a need nor a bar is known).
		/// </summary>
		public static long Cap(long needValue, int marginPermille, long barValue)
		{
			var basis = Math.Max(needValue, barValue);
			if (basis <= 0)
				return 0;

			// The margin never lowers the commit under the bar itself.
			var margin = Math.Clamp(marginPermille, MinMarginPermille, MaxMarginPermille);
			var wanted = (long)(((decimal)basis * margin + 999) / 1000);
			return Math.Max(wanted, Math.Max(0, barValue));
		}

		/// <summary>
		/// How much of its free pool each member sends, in the order of <paramref name="members"/>. Filled by travel time, then by key
		/// (ordinal), so the result does not depend on the order of the list. <paramref name="cap"/> 0 or less = every whole pool.
		/// The last member filled sends only what is still missing.
		/// </summary>
		public static long[] Allot(IReadOnlyList<(string Key, long Pool, int TravelTicks)> members, long cap)
		{
			var allot = new long[members.Count];
			if (cap <= 0)
			{
				for (var i = 0; i < members.Count; i++)
					allot[i] = Math.Max(0, members[i].Pool);

				return allot;
			}

			var order = new int[members.Count];
			for (var i = 0; i < order.Length; i++)
				order[i] = i;

			Array.Sort(order, (a, b) =>
			{
				var byTravel = members[a].TravelTicks.CompareTo(members[b].TravelTicks);
				return byTravel != 0 ? byTravel : string.CompareOrdinal(members[a].Key, members[b].Key);
			});

			var missing = cap;
			foreach (var i in order)
			{
				if (missing <= 0)
					break;

				allot[i] = Math.Min(Math.Max(0, members[i].Pool), missing);
				missing -= allot[i];
			}

			return allot;
		}

		/// <summary>
		/// The unit bar next to the value cap: when the seats with an allotment hold fewer units between them than <paramref name="barUnits"/>, the next
		/// nearest seats with units are opened too (an allotment of 1: they may send units until the order reaches the unit bar), until the opened seats
		/// hold the bar. <paramref name="units"/> = the published unit count of each member's pool. Same order as <see cref="Allot"/>.
		/// </summary>
		public static void OpenForUnits(IReadOnlyList<(string Key, long Pool, int TravelTicks)> members, IReadOnlyList<int> units, long[] allot, int barUnits)
		{
			var order = new int[members.Count];
			for (var i = 0; i < order.Length; i++)
				order[i] = i;

			Array.Sort(order, (a, b) =>
			{
				var byTravel = members[a].TravelTicks.CompareTo(members[b].TravelTicks);
				return byTravel != 0 ? byTravel : string.CompareOrdinal(members[a].Key, members[b].Key);
			});

			long held = 0;
			foreach (var i in order)
				if (allot[i] > 0)
					held += Math.Max(0, units[i]);

			foreach (var i in order)
			{
				if (held >= barUnits)
					break;

				if (allot[i] > 0 || units[i] <= 0 || members[i].Pool <= 0)
					continue;

				allot[i] = 1;
				held += units[i];
			}
		}
	}
}
