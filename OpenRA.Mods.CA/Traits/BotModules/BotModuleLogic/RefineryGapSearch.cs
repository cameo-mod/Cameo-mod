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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// REFINERY-GAP-01: the pure, resumable search for the site of a released refinery. Order of preference: a site the refinery gap test admits
	/// (RefinerySiteSearchLogic.AdmitSample) at full friendly spacing, then an admitted site at a lower spacing tier, then the site with the smallest gap.
	/// The gap of a footprint changes by at most one when it moves one cell, so a bad cell rules out its neighbours and most of the area is skipped.
	/// No world access and no random draw: the caller owns the gap, the legality and the spacing tier.
	/// </summary>
	public sealed class RefineryGapSearch
	{
		public enum Outcome { Running, Site, None }

		// A key below this is an admitted site at full spacing: nothing can beat it by more than a cell, so the search ends there.
		const int AdmittedAtFullSpacing = 3;
		const int AdmittedKeys = 9;

		readonly PlaceAnywhereCA.Rect[] rects;
		readonly long[] byFloor;
		readonly HashSet<CPos> judged = new();
		int measured;
		int next;
		int column;
		int row;
		int bestKey = int.MaxValue;

		public RefineryGapSearch(PlaceAnywhereCA.Rect[] rects)
		{
			this.rects = rects;
			byFloor = new long[rects.Length];
		}

		public CPos? Best { get; private set; }
		public int BestGap { get; private set; } = int.MaxValue;

		/// <summary>How many cells had their legality tested so far.</summary>
		public int Tested { get; private set; }

		/// <summary>Smaller wins. Admitted gaps (0-2) take 0-8 by spacing tier (0-2); every other gap follows in its own order.</summary>
		public static int Key(int gap, int spacingTier) =>
			RefinerySiteSearchLogic.AdmitSample(gap) ? Math.Clamp(spacingTier, 0, 2) * 3 + gap : gap >= int.MaxValue - 6 ? int.MaxValue : gap + 6;

		/// <summary>The largest gap that can still beat <paramref name="key"/>.</summary>
		public static int Reach(int key) =>
			key == int.MaxValue ? int.MaxValue - 7 : key <= AdmittedAtFullSpacing ? key - 1 : key <= AdmittedKeys ? 2 : key - 7;

		/// <summary>One visit. Every gap measured spends one unit of <paramref name="budget"/>. Site and None are final; Site leaves the answer in Best.</summary>
		public Outcome Step(int budget, Func<CPos, int> gapAt, Func<CPos, bool> legal, Func<CPos, int> spacingTier)
		{
			while (budget-- > 0)
			{
				// First the smallest gap each rectangle can hold, read from its middle cell; the most promising rectangle is searched first.
				if (measured < rects.Length)
				{
					var r = rects[measured];
					var floor = int.MaxValue;
					if (r.Count > 0)
					{
						var middle = gapAt(new CPos(r.X + r.W / 2, r.Y + r.H / 2));
						if (middle != int.MaxValue)
							floor = Math.Max(0, middle - Math.Max(r.W / 2, r.H / 2));
					}

					byFloor[measured] = ((long)floor << 32) | (uint)measured;
					if (++measured == rects.Length)
						Array.Sort(byFloor);

					continue;
				}

				if (next >= rects.Length || (int)(byFloor[next] >> 32) > Reach(bestKey))
					return Best == null ? Outcome.None : Outcome.Site;

				var rect = rects[(int)(byFloor[next] & uint.MaxValue)];
				var cell = new CPos(rect.X + column, rect.Y + row);
				var gap = gapAt(cell);
				var reach = Reach(bestKey);
				if (gap <= reach && judged.Add(cell))
				{
					Tested++;
					if (legal(cell))
					{
						var key = Key(gap, spacingTier(cell));
						if (key < bestKey)
						{
							bestKey = key;
							Best = cell;
							BestGap = gap;
							if (key < AdmittedAtFullSpacing)
								return Outcome.Site;
						}
					}
				}

				// No cell closer than gap - reach can beat the best one.
				column = gap > reach ? (int)Math.Min(rect.W, (long)column + gap - reach) : column + 1;
				if (column < rect.W)
					continue;

				column = 0;
				if (++row < rect.H)
					continue;

				row = 0;
				next++;
			}

			return Outcome.Running;
		}
	}
}
