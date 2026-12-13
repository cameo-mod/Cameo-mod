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

namespace OpenRA.Mods.CA.Traits
{
	// Orchestrator 12-13 (per-candidate scans): a value read at most once per world tick. The first read of a tick computes it; later
	// reads in the same tick return that value; the first read of a new tick computes it again. A change made mid-tick is seen on the
	// next tick, the same snapshot precedent as the census.
	public sealed class TickCacheCA<T>
	{
		int tick;
		bool filled;
		T value;

		public T Get(int worldTick, Func<T> compute)
		{
			if (!filled || tick != worldTick)
			{
				value = compute();
				tick = worldTick;
				filled = true;
			}

			return value;
		}

		// B1 (Orchestrator 12-13): drops the value, so the next read computes again whatever the tick. UB's own tick calls this first (BotTick).
		public void Reset() => filled = false;
	}
}
