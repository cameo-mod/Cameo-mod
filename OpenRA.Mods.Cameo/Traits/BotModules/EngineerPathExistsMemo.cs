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
	/// PERF-UB-ENG-02: the terrain-only existence answer (PathExistsForLocomotor) for one (locomotor, source, target),
	/// remembered for the world tick it was computed in. The engine answer reads terrain only, and the Engineer's refused
	/// path asks the same pair again within one tick (the capture ranking, then its route gate), so the scan ran twice.
	/// Both answers are kept, so a NoPath is remembered too. A tick change clears the table. Pure (no World): the caller passes the tick.
	/// Assumption: terrain does not change between two calls in the same tick; a terrain change is seen from the next tick.
	/// </summary>
	public sealed class EngineerPathExistsMemo<TLocomotor> where TLocomotor : class
	{
		readonly Dictionary<(TLocomotor Locomotor, CPos From, CPos To), bool> known = [];
		int tick = int.MinValue;

		public int Count => known.Count;

		public bool TryGet(int now, TLocomotor locomotor, CPos from, CPos to, out bool exists)
		{
			Roll(now);
			return known.TryGetValue((locomotor, from, to), out exists);
		}

		public void Store(int now, TLocomotor locomotor, CPos from, CPos to, bool exists)
		{
			Roll(now);
			known[(locomotor, from, to)] = exists;
		}

		void Roll(int now)
		{
			if (now == tick)
				return;

			known.Clear();
			tick = now;
		}
	}
}
