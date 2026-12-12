#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// M2-d K1 (M2D_MCV_SINGLE_ISSUER_COMMIT_PLAN_01 section 3a): the waypoint thinning for an MCV plan's Via. The manager drives the plan's waypoints
	/// (BotMcvPlan.Via, at most BotMcvPlan.MaxPlanVia), so the planner thins its safe route first and never truncates it. Pure, no world.
	/// </summary>
	public static class McvViaThin
	{
		/// <summary>
		/// Keeps a waypoint only when the straight leg from the last kept point (the start at first) to the point after it (the site after the last) is
		/// not safe (<paramref name="legSafe"/> false): a waypoint the MCV can skip on a safe straight leg goes. The order is kept and nothing is added.
		/// </summary>
		public static List<CPos> Thin(IReadOnlyList<CPos> wps, CPos start, CPos site, Func<CPos, CPos, bool> legSafe)
		{
			var kept = new List<CPos>();
			if (wps == null || wps.Count == 0)
				return kept;

			var anchor = start;
			for (var i = 0; i < wps.Count; i++)
			{
				var next = i + 1 < wps.Count ? wps[i + 1] : site;
				if (legSafe(anchor, next))
					continue;

				kept.Add(wps[i]);
				anchor = wps[i];
			}

			return kept;
		}

		/// <summary>
		/// The plan's Via: the thinned waypoints when at most <see cref="BotMcvPlan.MaxPlanVia"/> remain. False (and an empty Via) when more remain:
		/// the field is not reachable on this ask (the route is never cut short, so the MCV never leaves it half way).
		/// </summary>
		public static bool TryPlanVia(IReadOnlyList<CPos> wps, CPos start, CPos site, Func<CPos, CPos, bool> legSafe, out ImmutableArray<CPos> via)
		{
			var kept = Thin(wps, start, site, legSafe);
			if (kept.Count > BotMcvPlan.MaxPlanVia)
			{
				via = ImmutableArray<CPos>.Empty;
				return false;
			}

			via = kept.ToImmutableArray();
			return true;
		}
	}
}
