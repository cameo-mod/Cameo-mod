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

using System.Collections.Generic;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModuleInfo
	{
		[Desc("ENGINEER-NO-ROUTE-MEMORY-01 (row engineer_no_route_memory_01): the safety ranking runs no route search for a capture site whose",
			"route-retry wait (RouteRetryEnabled) still runs. The site is ranked as \"no route\", which is what its last route gate said, and the gate",
			"skips it during that wait anyway. Only the refusal is remembered; a found route never is. Needs RouteRetryEnabled.",
			"False = the ranking searches a route to every near site at every visit, as before.")]
		public readonly bool RankSkipsHeldSites = false;
	}

	/// <summary>ENGINEER-NO-ROUTE-MEMORY-01, pure and testable without a world. It reads the route-retry memos (keyed by actor id; no actor is kept)
	/// and never writes them.</summary>
	public static class EngineerRankHeld
	{
		/// <summary>True = the site's last route was refused and its wait has not ended. A site with no memo, or a due one, is searched as before.</summary>
		public static bool Waiting(Dictionary<uint, RouteRetryMemo> memos, uint actorId, bool switchOn, int worldTick) =>
			switchOn && memos.TryGetValue(actorId, out var memo) && worldTick < memo.NextTick;
	}

	public partial class EngineerBotModule
	{
#if CAMEO_DEV_LOGGING
		int rankHeldSkips; // ENGINEER-NO-ROUTE-MEMORY-TIMING-01 (DEV only)
		int rankHeldLineTick;
#endif

		// Asked by SafeRoute for the caller "rank" only (RankBySafety). The answer "no route" gets the score a failed search gets today.
		// A capturer under way (the recheck), the route gate, the sneak and the drop routes never come here.
		bool RankSearchHeld(Actor target)
		{
			if (!Info.RankSkipsHeldSites || !RouteRetryOn)
				return false;

			// The same topology sync as the gate: a changed bridge clears the waits before they are read.
			SyncRouteRetryTopology();
			if (!EngineerRankHeld.Waiting(routeRetry, target.ActorID, true, world.WorldTick))
				return false;

#if CAMEO_DEV_LOGGING
			// ENGINEER-NO-ROUTE-MEMORY-TIMING-01 (DEV only): the searches not run, one line per 250 ticks at most.
			rankHeldSkips++;
			if (world.WorldTick > 10 && world.WorldTick - rankHeldLineTick >= 250 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
			{
				Log.Write("debug", $"ENG-RANK-HELD-01 seat={player.InternalName} tick={world.WorldTick} skipped_searches={rankHeldSkips} retry_memos={routeRetry.Count}");
				rankHeldSkips = 0;
				rankHeldLineTick = world.WorldTick;
			}
#endif
			return true;
		}
	}
}
