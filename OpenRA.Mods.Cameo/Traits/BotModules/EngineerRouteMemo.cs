#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// ENGINEER-CAPTURE-01 F-1 (ENGINEER_CAPTURE_RCA_01 R1): the safe routes found in ONE world tick, keyed by (capturer, target). The capture ranking searches a route for each
	/// of its nearest targets and the route gate of the same visit needs the same route; without this memo the gate searches again, finds the per-tick call cap spent by the
	/// ranking and is deferred, so the generic capture pass never assigns. Pure (no World): it rolls over when the tick changes, so a route is never reused across ticks.
	/// Only a found route is kept. A null (deferred, overrun, no path) is never remembered, so the next call decides afresh and every refusal still counts as before.
	/// </summary>
	public sealed class EngineerRouteMemo
	{
		readonly Dictionary<(uint Capturer, uint Target), List<CPos>> routes = [];
		int tick = -1;

		public int Count => routes.Count;

		public bool TryGet(int now, uint capturer, uint target, out List<CPos> route)
		{
			Roll(now);
			return routes.TryGetValue((capturer, target), out route);
		}

		public void Store(int now, uint capturer, uint target, List<CPos> route)
		{
			if (route == null || route.Count == 0)
				return;

			Roll(now);
			routes[(capturer, target)] = route;
		}

		void Roll(int now)
		{
			if (now == tick)
				return;

			routes.Clear();
			tick = now;
		}
	}
}
