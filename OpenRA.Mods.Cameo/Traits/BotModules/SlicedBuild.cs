#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections;

namespace OpenRA.Mods.Cameo.Traits
{
	// TACMAP-SPIKE-01 S2: a topology build as a resumable run. The work is an iterator: each MoveNext performs one bounded unit
	// (one cell visit, one candidate, one flood step) and returns. Step(cap) runs at most cap units per world tick, so no tick
	// exceeds the cap. The result is double-buffered: finish() builds the new topology only when every unit has run, and nothing
	// is published before Done, so the caller keeps the live topology until the new one is complete.
	// FINISH CONTRACT (Luna FIX on 038e4d74, Orchestrator ruling): every piece of work (each cell visit, scan candidate, flood step)
	// is yielded by the units, one bounded MoveNext at a time. finish is only the publish: it hands over a draft the units already
	// built, in O(1) (a field read or a reference swap). It must not iterate cells, scan, flood, or do work proportional to the map.
	// Work that is still needed at the end is yielded as units instead. SlicedBuildTest pins that finish runs once, after the last
	// unit, and that no unit runs after it.
	internal sealed class SlicedBuild<T>
	{
		readonly IEnumerator work;
		readonly Func<T> finish;

		public SlicedBuild(IEnumerable units, Func<T> finish)
		{
			work = (units ?? throw new ArgumentNullException(nameof(units))).GetEnumerator();
			this.finish = finish ?? throw new ArgumentNullException(nameof(finish));
		}

		public bool Done { get; private set; }

		// Only meaningful once Done; the live topology must not read it before then.
		public T Result { get; private set; }

		// Runs at most cap units and returns how many ran (never more than cap). A step after Done runs nothing.
		public int Step(int cap)
		{
			var limit = Math.Max(1, cap);
			var used = 0;
			while (!Done && used < limit)
			{
				if (!work.MoveNext())
				{
					Result = finish();
					Done = true;
					break;
				}

				used++;
			}

			return used;
		}
	}
}
