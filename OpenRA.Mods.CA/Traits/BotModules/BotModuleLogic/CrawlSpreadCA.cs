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
	/// <summary>One place the crawl grows toward: the cell, the squared distance from the base edge to it, and its kind for the log.</summary>
	public readonly record struct CrawlGoalCA(CPos Cell, int Before, string Kind);

	/// <summary>One legal site: progress toward the goal in 1/16 cells (negative = behind the base edge), free cells to the nearest own building, and the score.</summary>
	public readonly record struct CrawlSiteCA(CPos Cell, long Progress, int Gap, long Score, bool Lost, bool Native);

	/// <summary>
	/// CRAWL-SPREAD-DIR-01 (USER 12-22: buildings as far apart as possible, toward resources and the enemy, never to the back; row crawl_spread_dir_01): the pure rules.
	/// No world access and no random draw in this class.
	/// </summary>
	public static class CrawlSpreadCA
	{
		public const string ProgressKnob = "bb.crawl_progress_weight";
		public const string GapKnob = "bb.crawl_gap_weight";
		public const string ReachKnob = "bb.crawl_goal_reach_cells";

		// Four cells of gap weigh as much as one cell of progress. The bounds keep the gap weight below the progress weight.
		public const int ProgressPrior = 1000;
		public const int ProgressMin = 500;
		public const int ProgressMax = 2000;
		public const int GapPrior = 250;
		public const int GapMin = 0;
		public const int GapMax = 400;
		public const int ReachPrior = 2;
		public const int ReachMin = 1;
		public const int ReachMax = 6;

		/// <summary>One cell of progress.</summary>
		public const int Unit = 16;

		public static long Length(long squared) => Exts.ISqrt(squared * Unit * Unit);

		/// <summary>A goal within <paramref name="reach"/> cells of the base edge is done: ore cells cannot be built on, so the edge never gets to distance 0.</summary>
		public static bool Reached(int before, int reach) => before < (reach + 1) * (reach + 1);

		/// <summary>The goals still open, in their order. All reached: the one the base is farthest from, so there is always a direction.</summary>
		public static List<CrawlGoalCA> Open(IReadOnlyList<CrawlGoalCA> goals, int reach)
		{
			var open = new List<CrawlGoalCA>();
			CrawlGoalCA? farthest = null;
			foreach (var goal in goals)
			{
				if (!Reached(goal.Before, reach))
					open.Add(goal);

				if (farthest == null || goal.Before > farthest.Value.Before)
					farthest = goal;
			}

			if (open.Count == 0 && farthest != null)
				open.Add(farthest.Value);

			return open;
		}

		/// <summary>Free cells between two rectangles (0 = they touch or overlap).</summary>
		public static int Gap(PlaceAnywhereCA.Rect a, PlaceAnywhereCA.Rect b) =>
			Math.Max(0, Math.Max(Math.Max(b.X - (a.X + a.W), a.X - (b.X + b.W)), Math.Max(b.Y - (a.Y + a.H), a.Y - (b.Y + b.H))));

		/// <summary>Free cells to the nearest own building, counted up to the building's own placement reach.</summary>
		public static int FreeGap(PlaceAnywhereCA.Rect site, IReadOnlyList<PlaceAnywhereCA.Rect> own, int reach)
		{
			var free = Math.Max(0, reach);
			foreach (var other in own)
				free = Math.Min(free, Gap(site, other));

			return free;
		}

		public static long Score(long progress, int gap, int progressWeight, int gapWeight) =>
			progress * progressWeight + (long)gap * Unit * gapWeight;

		public static bool Forward(in CrawlSiteCA site) => site.Progress >= Unit;

		/// <summary>A site not just lost beats a lost one, then a site at least one cell forward beats one that is not, then the score decides. A tie keeps the earlier site.</summary>
		public static bool Better(in CrawlSiteCA a, in CrawlSiteCA b)
		{
			if (a.Lost != b.Lost)
				return !a.Lost;

			var forward = Forward(a);
			return forward != Forward(b) ? forward : a.Score > b.Score;
		}

		/// <summary>The squared distance from a cell to the nearest cell of a rectangle.</summary>
		public static long DistanceSq(PlaceAnywhereCA.Rect rect, CPos cell)
		{
			long dx = Math.Max(0, Math.Max(rect.X - cell.X, cell.X - (rect.X + rect.W - 1)));
			long dy = Math.Max(0, Math.Max(rect.Y - cell.Y, cell.Y - (rect.Y + rect.H - 1)));
			return dx * dx + dy * dy;
		}

		// Sort key of a top-left cell: squared distance of the footprint centre to the goal in half cells (24 bits), a mixed tie value (8 bits), then Y and X
		// (16 bits each). The tie value comes before Y and X, so cells at the same distance are not taken north or west first.
		public static ulong Key(CPos cell, CPos goal, CVec dims, uint salt)
		{
			var dx = 2L * cell.X + dims.X - 1 - 2 * goal.X;
			var dy = 2L * cell.Y + dims.Y - 1 - 2 * goal.Y;
			var distance = (ulong)Math.Min(dx * dx + dy * dy, 0xFFFFFF);
			return (distance << 40) | ((ulong)Mix(cell, salt) << 32) | ((ulong)(uint)(cell.Y + 32768) << 16) | (uint)(cell.X + 32768);
		}

		static uint Mix(CPos cell, uint salt)
		{
			unchecked
			{
				var h = ((uint)cell.X * 73856093u) ^ ((uint)cell.Y * 19349663u) ^ (salt * 83492791u);
				h ^= h >> 15;
				h *= 2654435761u;
				return h >> 24;
			}
		}

		public static CPos CellOf(ulong key) => new((int)(key & 0xFFFF) - 32768, (int)((key >> 16) & 0xFFFF) - 32768);
	}

	/// <summary>
	/// The bounded search of one READY building. Each step either builds one sorted list (the cells around the few providers nearest the goal) or tests a grant of cells,
	/// nearest the goal first. A goal with a site at least one cell forward ends the search; otherwise the next goal is tried. No goal gives one: the best site at the
	/// base edge toward the first goal. No legal cell seen at all: the first goal's cells are walked on until the end or the deadline.
	/// </summary>
	public sealed class CrawlSpreadPass
	{
		/// <summary>Candidate rectangles (one per provider) in one list.</summary>
		public const int ProvidersPerList = 8;

		/// <summary>Visits without a legal cell before the next goal gets its turn.</summary>
		public const int EmptyVisits = 10;

		readonly record struct NativeCell(CPos Cell, CVec[] Tiles, CVec Dims, bool Lost, bool Keep);

		readonly IReadOnlyList<CrawlGoalCA> goals;
		readonly IReadOnlyList<PlaceAnywhereCA.Rect> rects, own;
		readonly CVec[] tiles;
		readonly CVec dims;
		readonly int reach, progressWeight, gapWeight, mapCells;
		readonly Func<CPos, int> index;
		readonly uint salt;

		NativeCell? native;

		int goal, batch, next, empty, visits, found;
		long[] order;
		bool[] seen;
		CPos[] cells;
		bool anyFound, walkOn;
		CrawlSiteCA? best, second;

		public CrawlSiteCA? Winner { get; private set; }
		public CrawlSiteCA? Alternative { get; private set; }
		public CrawlSiteCA? NativeSite { get; private set; }
		public CrawlGoalCA WinnerGoal { get; private set; }
		public int Tested { get; private set; }
		public int Legal { get; private set; }
		public int LastTested { get; private set; }
		public bool LastListed { get; private set; }

		public CrawlSpreadPass(IReadOnlyList<CrawlGoalCA> goals, IReadOnlyList<PlaceAnywhereCA.Rect> rects, IReadOnlyList<PlaceAnywhereCA.Rect> own,
			CVec[] tiles, CVec dims, int reach, int progressWeight, int gapWeight, Func<CPos, int> index, int mapCells, uint salt)
		{
			this.goals = goals;
			this.rects = rects;
			this.own = own;
			this.tiles = tiles;
			this.dims = dims;
			this.reach = reach;
			this.progressWeight = progressWeight;
			this.gapWeight = gapWeight;
			this.index = index;
			this.mapCells = mapCells;
			this.salt = salt;
		}

		/// <summary>The cell of today's chooser competes under the same rules. <paramref name="keep"/> (the planner's link): it wins at once when it is a cell or more forward.</summary>
		public void SetNative(CPos cell, CVec[] shape, CVec size, bool lost, bool keep) => native = new NativeCell(cell, shape, size, lost, keep);

		CrawlSiteCA Measure(CPos cell, CVec[] shape, CVec size, bool lost, bool isNative)
		{
			var target = goals[goal];
			var after = int.MaxValue;
			foreach (var tile in shape)
				after = Math.Min(after, (cell + tile - target.Cell).LengthSquared);

			var progress = CrawlSpreadCA.Length(target.Before) - CrawlSpreadCA.Length(after);
			var gap = CrawlSpreadCA.FreeGap(new PlaceAnywhereCA.Rect(cell.X, cell.Y, size.X, size.Y), own, reach);
			return new CrawlSiteCA(cell, progress, gap, CrawlSpreadCA.Score(progress, gap, progressWeight, gapWeight), lost, isNative);
		}

		void Consider(CrawlSiteCA site)
		{
			if (best == null || CrawlSpreadCA.Better(site, best.Value))
			{
				second = best;
				best = site;
			}
			else if (second == null || CrawlSpreadCA.Better(site, second.Value))
				second = site;
		}

		void BeginGoal()
		{
			order = new long[rects.Count];
			for (var i = 0; i < rects.Count; i++)
				order[i] = (CrawlSpreadCA.DistanceSq(rects[i], goals[goal].Cell) << 20) | (long)i;

			Array.Sort(order);
			seen = new bool[mapCells];
			batch = next = empty = visits = found = 0;
			best = second = null;
			if (native is not NativeCell today)
				return;

			var site = Measure(today.Cell, today.Tiles, today.Dims, today.Lost, true);
			NativeSite ??= site;
			Consider(site);
		}

		void BuildList()
		{
			var keys = new List<ulong>();
			var end = Math.Min(order.Length, batch + ProvidersPerList);
			while (batch < end)
			{
				var rect = rects[(int)(order[batch++] & 0xFFFFF)];
				for (var y = rect.Y; y < rect.Y + rect.H; y++)
					for (var x = rect.X; x < rect.X + rect.W; x++)
					{
						var cell = new CPos(x, y);
						var i = index(cell);
						if (i < 0 || seen[i])
							continue;

						seen[i] = true;
						keys.Add(CrawlSpreadCA.Key(cell, goals[goal].Cell, dims, salt));
					}
			}

			var sorted = keys.ToArray();
			Array.Sort(sorted);
			cells = new CPos[sorted.Length];
			for (var i = 0; i < sorted.Length; i++)
				cells[i] = CrawlSpreadCA.CellOf(sorted[i]);

			next = 0;
		}

		/// <summary>One step. True = another step is needed; false = the search ended and <see cref="Winner"/> holds the site (null = no legal cell seen).</summary>
		public bool Step(int budget, int visitLimit, bool deadline, Func<CPos, bool> legal, Func<CPos, bool> lost)
		{
			LastTested = 0;
			LastListed = false;
			if (goals.Count == 0)
				return false;

			if (order == null)
			{
				BeginGoal();
				if (goal == 0 && native is NativeCell { Keep: true, Lost: false } && best is CrawlSiteCA kept && CrawlSpreadCA.Forward(kept))
					return End(kept);
			}

			if (deadline)
				return EndNow();

			if (cells == null)
			{
				BuildList();
				LastListed = true;
				return true;
			}

			var end = Math.Min(cells.Length, next + Math.Max(1, budget));
			while (next < end)
			{
				var cell = cells[next++];
				LastTested++;
				if (!legal(cell))
					continue;

				found++;
				Legal++;
				Consider(Measure(cell, tiles, dims, lost(cell), false));
			}

			Tested += LastTested;
			if (found > 0)
				return (next < cells.Length && ++visits < visitLimit) || EndGoal();

			if (!walkOn && ++empty >= EmptyVisits)
				return EndGoal();

			if (next < cells.Length)
				return true;

			if (batch >= order.Length)
				return EndGoal();

			cells = null;
			return true;
		}

		bool EndGoal()
		{
			if (best is CrawlSiteCA site && CrawlSpreadCA.Forward(site))
				return End(site);

			KeepFallback();
			if (!walkOn && ++goal < goals.Count)
			{
				order = null;
				cells = null;
				return true;
			}

			if (anyFound || walkOn)
				return EndNow();

			// Only the native cell, or nothing: look on around the first goal before the building goes to the back.
			walkOn = true;
			goal = 0;
			order = null;
			cells = null;
			return true;
		}

		internal bool PreferUnlost { get; set; }

		// The first goal with a scanned site gives the fallback; before that the first goal's native cell.
		void KeepFallback()
		{
			if (best == null || (PreferUnlost && Winner is CrawlSiteCA saved && saved.Lost != best.Value.Lost
				? best.Value.Lost : anyFound || (Winner != null && found == 0)))
				return;

			anyFound = found > 0;
			Winner = best;
			Alternative = second;
			WinnerGoal = goals[goal];
		}

		bool EndNow()
		{
			if (best is CrawlSiteCA site && CrawlSpreadCA.Forward(site) && goal < goals.Count)
				return End(site);

			if (goal < goals.Count)
				KeepFallback();

			return false;
		}

		bool End(CrawlSiteCA site)
		{
			if (LostCellLinkCA.KeepEarlier(PreferUnlost, Winner, site))
				return false;

			Winner = site;
			Alternative = second;
			WinnerGoal = goals[goal];
			return false;
		}
	}
}
