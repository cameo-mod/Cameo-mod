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
	/// <summary>One building that comes next: in production or finished (Started), or only wanted.</summary>
	public readonly record struct CrawlWantCA(CrawlPieceCA Piece, bool Started);

	/// <summary>
	/// What one finished building asked of the plan. It is refused the planned spots until its search is over or it is late; then it gets the spot that hurts least,
	/// and after a second search without a cell every spot. So a finished building is never held for good by the plan.
	/// </summary>
	public sealed class CrawlAskCA
	{
		public const int StrikesToOpen = 3;

		/// <summary>The one new plan this building may cause.</summary>
		public bool Remade;

		/// <summary>Its spot was chosen and no order went out. The plan does not place it any more; the searches of a finished building do.</summary>
		public bool Missed;

		CrawlOpeningCA? best;
		int strikes;

		/// <summary>The first spot it may take ground from. MaxValue = none.</summary>
		public int Opens { get; private set; } = int.MaxValue;

		/// <summary>True = refused, and the spot is remembered.</summary>
		public bool Refuse(in CrawlOpeningCA opening)
		{
			if (opening.Spot >= Opens)
				return false;

			if (best == null || CrawlSpotsCA.Better(opening, best.Value))
				best = opening;

			return true;
		}

		/// <summary>The search is over, or the building is late. False = the plan refused it nothing, so the plan is not the cause.</summary>
		public bool Open()
		{
			if (best is not CrawlOpeningCA opening)
				return false;

			Opens = Opens == int.MaxValue ? opening.Spot : 0;
			best = null;
			return true;
		}

		/// <summary>Late: the first opening only. A second one needs a search that ended.</summary>
		public void Late()
		{
			if (Opens == int.MaxValue)
				Open();
		}

		/// <summary>The last check before the order refused it. True = it stays refused; the third time everything opens.</summary>
		public bool Strike()
		{
			if (++strikes < StrikesToOpen)
				return true;

			Opens = 0;
			best = null;
			return false;
		}
	}

	/// <summary>
	/// CRAWL-PATH5-01, slice P2: the plan one bot keeps. The spots are closed to every building but their own (USER 12-25). A placed piece leaves the plan and its ground
	/// stays taken until the building stands. Pure state: the caller asks the world.
	/// </summary>
	public sealed class CrawlPlanCA
	{
		/// <summary>Ticks between two looks at the plan when nothing changed it.</summary>
		public const int LookTicks = 25;

		/// <summary>A finished building this old is late: the visit after the next would pass the 75 ticks of the USER.</summary>
		public const int LateTicks = 35;

		/// <summary>An order that did not land by then has failed.</summary>
		public const int OrderTicks = 75;

		/// <summary>The observed enemy side moves by a few cells all the time: within this distance it is the same goal.</summary>
		public const int GoalDrift = 8;

		public const string PiecesKnob = "bb.crawl_ahead_pieces";
		public const int PiecesPrior = 5;
		public const int PiecesMin = 1;
		public const int PiecesMax = 8;

		public const string StallKnob = "bb.crawl_ahead_stall_ticks";
		public const int StallPrior = 1500;
		public const int StallMin = 500;
		public const int StallMax = 4500;

		readonly List<CrawlPlannedCA> spots = new();
		readonly List<(CrawlPlannedCA Spot, object Item, int Tick)> ordered = new();
		int progressAt;
		int? givenUpAt;

		public IReadOnlyList<CrawlPlannedCA> Spots => spots;
		public CPos? Goal { get; private set; }

		/// <summary>Changes with the plan. A drawing begun before is void.</summary>
		public int Revision { get; private set; }

		public int Orders => ordered.Count;

		public CrawlPlannedCA Ordered(int index) => ordered[index].Spot;

		public bool InOrder(object item)
		{
			foreach (var order in ordered)
				if (ReferenceEquals(order.Item, item))
					return true;

			return false;
		}

		public static bool SameGoal(CPos a, CPos b) => (a - b).LengthSquared <= GoalDrift * GoalDrift;

		/// <summary>A new goal, or none: every spot is given back.</summary>
		public void Begin(CPos? goal, int now)
		{
			if (goal == null && Goal == null)
				return;

			Goal = goal;
			givenUpAt = null;
			progressAt = now;
			Cut(0);
		}

		/// <summary>The plan ends before this spot.</summary>
		public void Cut(int spot)
		{
			if (spot >= spots.Count)
				return;

			spots.RemoveRange(spot, spots.Count - spot);
			Revision++;
		}

		public void Extend(IReadOnlyList<CrawlPlannedCA> path)
		{
			if (path.Count == 0)
				return;

			spots.AddRange(path);
			Revision++;
		}

		/// <summary>The plan after <see cref="CrawlSpotsCA.Trade"/>.</summary>
		public void Swap(IReadOnlyList<CrawlPlannedCA> traded)
		{
			spots.Clear();
			spots.AddRange(traded);
			Revision++;
		}

		/// <summary>The spot of this building. -1 = it has none.</summary>
		public int IndexOf(in CrawlPieceCA building)
		{
			for (var i = 0; i < spots.Count; i++)
				if (spots[i].Piece.Kind == CrawlKindCA.Real && spots[i].Piece.Builder == building.Builder && spots[i].Piece.Name == building.Name)
					return i;

			return -1;
		}

		/// <summary>A finished building without a spot stands on a filler's ground.</summary>
		public void Fill(int filler, in CrawlPieceCA building)
		{
			spots[filler] = spots[filler] with { Piece = building };
			Revision++;
		}

		/// <summary>A finished building without a spot gets this ground. The plan ends before the first spot it touches.</summary>
		public void Take(in CrawlPlannedCA site)
		{
			if (CrawlSpotsCA.Taken(spots, site.Piece, site.Cell) is CrawlOpeningCA opening)
				Cut(opening.Spot);

			spots.Add(site);
			Revision++;
		}

		/// <summary>This item is looked at again, so its last order did not land.</summary>
		public void Asked(object item) => ordered.RemoveAll(o => ReferenceEquals(o.Item, item));

		/// <summary>Whether the building would stand on ground an order of this bot has just taken.</summary>
		public bool OnOrder(in CrawlPieceCA building, CPos cell)
		{
			foreach (var order in ordered)
				if (CrawlSpotsCA.AnyIn(building.Tiles, cell, order.Spot.Rect))
					return true;

			return false;
		}

		/// <summary>Whether the plan closes this ground to the building. The refinery is never closed out: the plan gives way to it.</summary>
		public bool Closed(in CrawlPieceCA building, CPos cell, CrawlAskCA ask, out CrawlOpeningCA opening)
		{
			opening = default;
			if (building.Kind == CrawlKindCA.Refinery)
				return false;

			if (OnOrder(building, cell))
			{
				opening = new CrawlOpeningCA(cell, -1, true);
				return true;
			}

			if (CrawlSpotsCA.Taken(spots, building, cell) is not CrawlOpeningCA taken)
				return false;

			opening = taken;
			return ask == null || ask.Refuse(taken);
		}

		/// <summary>The order for this building was sent. Its spot leaves the plan; a building that took other ground ends the plan before the first spot it touches.</summary>
		public void NoteOrder(object item, in CrawlPieceCA building, CPos cell, int now)
		{
			var at = CrawlSpotsCA.PieceAt(spots, building, cell);
			var spot = new CrawlPlannedCA(building, cell, 0, 0, false);
			if (at >= 0)
			{
				spot = spots[at];
				spots.RemoveAt(at);
				Revision++;
			}
			else if (CrawlSpotsCA.Taken(spots, building, cell) is CrawlOpeningCA taken)
				Cut(taken.Spot);

			// A wall line is meant to touch the next one, and no piece hangs on a defence: their ground is not held.
			if (building.Kind == CrawlKindCA.Other)
				return;

			ordered.Add((spot, item, now));
			progressAt = now;
			Revision++;
		}

		/// <summary>Forgets the orders that landed or failed.</summary>
		public void Settle(Func<CrawlPlannedCA, bool> stands, int now) => ordered.RemoveAll(o => now - o.Tick >= OrderTicks || stands(o.Spot));

		/// <summary>
		/// No piece placed and none in production for the whole time: the plan ends. It is not drawn again for this goal until <paramref name="mark"/> changes
		/// (a building was placed or lost, or a production started). True = no plan now.
		/// </summary>
		public bool Resting(int now, int limit, bool busy, int mark, out bool ended)
		{
			ended = false;
			if (givenUpAt is int given)
			{
				if (given == mark)
					return true;

				givenUpAt = null;
				progressAt = now;
			}

			if (busy)
				progressAt = now;

			if (now - progressAt < limit)
				return false;

			ended = true;
			givenUpAt = mark;
			Cut(0);
			return true;
		}

		/// <summary>
		/// How many spots from the first one stay. A spot goes when its ground is no longer good, when its building is no longer wanted, when a filler stands where a real
		/// building is known, or when a building in production has no spot and this one is not in production itself. The spots behind it go with it.
		/// <paramref name="open"/> gets the wanted buildings without a kept spot, in their order.
		/// </summary>
		public static int Kept(IReadOnlyList<CrawlPlannedCA> plan, IReadOnlyList<CrawlWantCA> wants, Func<int, bool> good, List<CrawlPieceCA> open)
		{
			open.Clear();
			var spotOf = new int[wants.Count];
			var wantOf = new int[plan.Count];
			Array.Fill(spotOf, -1);
			for (var i = 0; i < plan.Count; i++)
			{
				wantOf[i] = -1;
				if (plan[i].Piece.Kind == CrawlKindCA.Filler)
					continue;

				for (var w = 0; w < wants.Count && wantOf[i] < 0; w++)
					if (spotOf[w] < 0 && wants[w].Piece.Builder == plan[i].Piece.Builder && wants[w].Piece.Name == plan[i].Piece.Name)
					{
						spotOf[w] = i;
						wantOf[i] = w;
					}
			}

			var waiting = false;
			var started = false;
			for (var w = 0; w < wants.Count; w++)
				if (spotOf[w] < 0)
				{
					waiting = true;
					started |= wants[w].Started;
				}

			var kept = 0;
			while (kept < plan.Count)
			{
				var filler = plan[kept].Piece.Kind == CrawlKindCA.Filler;
				if (filler ? waiting : wantOf[kept] < 0 || (started && !wants[wantOf[kept]].Started))
					break;

				if (!good(kept))
					break;

				kept++;
			}

			for (var w = 0; w < wants.Count; w++)
				if (spotOf[w] < 0 || spotOf[w] >= kept)
					open.Add(wants[w].Piece);

			return kept;
		}
	}
}
