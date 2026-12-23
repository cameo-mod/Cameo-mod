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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PLACE-ANYWHERE-01 (playtest 12-09, USER: "there is always a space somewhere"): the pure parts of the whole-area placement fallback.
	/// A READY building whose preferred zone (front/back advisor, base radius) gave no cell is searched over every cell near our own
	/// buildable-area buildings, in a fixed order, under a per-visit budget with a resumable cursor. The saturation cancel may fire only after
	/// a COMPLETE pass found no legal cell. No random draw and no world access in this file: the caller owns the legality test.
	/// </summary>
	public static class PlaceAnywhereCA
	{
		/// <summary>Candidate work per Lane C grant. The bounds also apply to accepted learned snapshots.</summary>
		public const string CellBudgetKnob = "bb.place_anywhere_cells_per_tick";
		public const int CellBudget = 32;
		public const int MinCellBudget = 8;
		public const int MaxCellBudget = 64;

		public static int ResolveCellBudget(IBotLearnedKnobs knobs) =>
			RefineryLearn.Resolve(knobs, CellBudgetKnob, CellBudget, MinCellBudget, MaxCellBudget);

		/// <summary>A rectangle of candidate top-left cells: X, Y, width, height.</summary>
		public readonly record struct Rect(int X, int Y, int W, int H)
		{
			public int Count => Math.Max(0, W) * Math.Max(0, H);
		}

		/// <summary>Where the pass stands: which rectangle and which cell inside it come next.</summary>
		public readonly record struct Cursor(int Rect, int Cell);

		/// <summary>The candidate top-left cells for a building of footprint (footW, footH) that touches the provider footprint at (px, py, pw, ph) within <paramref name="adjacent"/> cells.</summary>
		public static Rect CandidateRect(int px, int py, int pw, int ph, int footW, int footH, int adjacent)
		{
			var a = Math.Max(0, adjacent);
			return new Rect(px - a - Math.Max(0, footW - 1), py - a - Math.Max(0, footH - 1), pw + 2 * a + Math.Max(0, footW - 1), ph + 2 * a + Math.Max(0, footH - 1));
		}

		/// <summary>PLACE-ANYWHERE-02: how often a pass whose provider set changed under it is run again before its verdict is accepted (a bound, so a churning base cannot keep a READY building forever).</summary>
		public const int MaxProviderRestarts = 3;

		/// <summary>
		/// PLACE-ANYWHERE-02: an order-free signature of the provider set a pass was built from (the actor ids). Two sets with the same members give the same value whatever the order;
		/// a provider that appeared or left changes it. Used to tell a pass whose domain is still current from one a new building has outgrown.
		/// </summary>
		public static long ProviderSignature(IReadOnlyList<uint> ids)
		{
			long sum = 0;
			long mix = 0;
			for (var i = 0; i < ids.Count; i++)
			{
				sum += ids[i];
				mix ^= (ids[i] + 0x9E3779B9L) * 0x85EBCA6BL;
			}

			return unchecked(sum * 1000003L ^ mix ^ ((long)ids.Count << 48));
		}

		/// <summary>
		/// PLACE-ANYWHERE-02: a pass that ended with no legal cell is a proof only when its provider set is still the one it started from; otherwise it runs again, at most
		/// <see cref="MaxProviderRestarts"/> times for one item (then the verdict is accepted, as before the row).
		/// </summary>
		public static bool PassMustRestart(bool rowOn, long signatureAtStart, long signatureNow, int restartsSoFar) =>
			rowOn && signatureAtStart != signatureNow && restartsSoFar < MaxProviderRestarts;

		/// <summary>
		/// PLACE-ANYWHERE-02: the native domain of an item WITHOUT RequiresBuildableArea is every map cell (the engine's IsCloseEnoughToBase accepts any), so its pass ends with one
		/// rectangle over the map bounds after the provider rectangles (near cells first). An item that has the requirement keeps the provider rectangles only.
		/// </summary>
		public static bool NeedsMapRect(bool rowOn, bool requiresBuildableArea) => rowOn && !requiresBuildableArea;

		/// <summary>
		/// The saturation cancel gate. Off, or no search ran (a plug, a deferred refinery): the old gate stands. On with a search: the cancel needs a pass that ran to the end and found no legal cell.
		/// </summary>
		public static bool MayCancel(bool armed, bool searchRan, bool searchComplete, bool legalCellFound)
		{
			return !armed || !searchRan || (searchComplete && !legalCellFound);
		}

		/// <summary>
		/// One resumable pass. Every cell inspected by the cursor spends one unit, including a duplicate skipped by <paramref name="seen"/>.
		/// An empty rectangle also spends one unit. Tested counts only legality calls. The first legal cell in rectangle order wins.
		/// Complete = the cursor is past the last rectangle; Found is set only with a legal cell.
		/// </summary>
		public readonly record struct Step(CPos? Found, int Tested, bool Complete, Cursor Next);

		public static Step Scan(IReadOnlyList<Rect> rects, Cursor start, int budget, HashSet<CPos> seen, Func<CPos, bool> legal)
		{
			var r = start.Rect;
			var c = start.Cell;
			var tested = 0;
			while (r < rects.Count && budget > 0)
			{
				budget--;
				var rect = rects[r];
				if (c >= rect.Count)
				{
					r++;
					c = 0;
					continue;
				}

				var cell = new CPos(rect.X + c % rect.W, rect.Y + c / rect.W);
				if (++c == rect.Count)
				{
					r++;
					c = 0;
				}

				if (seen != null && !seen.Add(cell))
					continue;

				tested++;
				if (legal(cell))
					return new Step(cell, tested, false, new Cursor(r, c));
			}

			return new Step(null, tested, r == rects.Count, new Cursor(r, c));
		}

		/// <summary>What a last-resort pass is bound to. The revision is 0 without a crawl plan; the objective is null unless a front objective claims the building.</summary>
		public readonly record struct PassKey(ProductionItem Item, BuildingInfo Footprint, FrontDefenseObjective? Objective, int PlanRevision);

		/// <summary>
		/// CRAWL-LASTRESORT-01: the memory of one item's last-resort pass. The pass takes the first legal cell that the crawl plan does not want and
		/// remembers the first legal one that it does want. Only when it has ended without another cell is that one used (USER: no defence on a
		/// planned cell, but a finished building is always placed when a legal cell exists). The area is not scanned again for it.
		/// </summary>
		public sealed class LastResort
		{
			/// <summary>So many passes prefer cells off the plan. If none of them gave a cell that was still good, the next pass takes any legal cell.</summary>
			public const int RankedPasses = 2;

			CPos? kept;
			bool ended;
			PassKey? bound;

			/// <summary>The number of the pass that runs now or gave the last cell, from 1.</summary>
			public int Pass { get; private set; } = 1;

			/// <summary>This visit's answer to the caller: the claimed search has used up its passes and changed again, so the objective is to be released.</summary>
			public bool ClaimSpent { get; private set; }

			public void Reset()
			{
				kept = null;
				ended = false;
				bound = null;
				ClaimSpent = false;
				Pass = 1;
			}

			/// <summary>
			/// One visit with at most <paramref name="budget"/> legality checks, all of them in Tested. A pass belongs to one <paramref name="key"/>: a visit
			/// with another one throws it away, and it counts as one of the preferring passes. A remembered cell is checked again on the visit after the
			/// pass has ended; until then the step is not Complete. For a claimed front objective no planned cell is used or remembered.
			/// </summary>
			public Step Scan(IReadOnlyList<Rect> rects, Cursor start, int budget, Func<CPos, bool> legal, Func<CPos, bool> planned, in PassKey key)
			{
				var claimed = key.Objective != null;
				ClaimSpent = false;
				if (bound is PassKey old && old != key)
				{
					// The last pass leaves out no legal cell, so a moving plan cannot hold it up. A claimed one has left out the planned cells: what it
					// has seen proves nothing for another key. The search then starts again without the claim.
					var last = Pass > RankedPasses;
					ClaimSpent = last && claimed && old.Objective != null;
					if (!last || old.Objective != null || old.Item != key.Item || old.Footprint != key.Footprint)
						start = default;

					if (!last)
						Pass++;

					kept = null;
					ended = false;
				}

				bound = key;
				if (ClaimSpent)
					return new Step(null, 0, false, default);

				if (ended && kept is CPos remembered)
				{
					kept = null;
					ended = false;
					if (legal(remembered))
						return new Step(remembered, 1, false, default);

					Pass++;
					return new Step(null, 1, false, default);
				}

				var step = PlaceAnywhereCA.Scan(rects, start, budget, null, cell =>
				{
					if (!legal(cell))
						return false;

					if (!planned(cell) || (!claimed && Pass > RankedPasses))
						return true;

					if (!claimed)
						kept ??= cell;

					return false;
				});

				ended = step.Complete && kept != null;
				return ended ? step with { Complete = false } : step;
			}
		}
	}
}
