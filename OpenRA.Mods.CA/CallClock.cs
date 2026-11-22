#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA
{
	/// <summary>
	/// World ticks that elapsed since this module was last called (RR_TICK_CENSUS_01 hits #3 and #4). A countdown that was written
	/// as "once per call" must subtract this instead of 1: a round-robin gated bot is called once per visit, so a per-call
	/// countdown ran N times slower in world ticks. While the module is called every tick this returns 1 every time, so the
	/// subtraction is identical to the old decrement; the first call also returns 1. Integer arithmetic only.
	/// </summary>
	public sealed class CallClock
	{
		int last = int.MinValue;

		/// <summary>Ticks since the previous call (at least 1); 1 on the first call.</summary>
		public int Elapsed(int now)
		{
			var delta = last == int.MinValue ? 1 : now - last;
			last = now;
			return Math.Max(1, delta);
		}

		/// <summary>Forget the previous call (a module that was disabled and is enabled again must not count the disabled time).</summary>
		public void Reset() => last = int.MinValue;
	}
}
