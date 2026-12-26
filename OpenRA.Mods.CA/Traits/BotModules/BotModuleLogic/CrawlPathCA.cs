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
	/// <summary>What a planned building is. Other = a type the spread rule does not handle (defence, wall, plug-in, tech): it is never planned as a link.</summary>
	public enum CrawlKindCA
	{
		Real,
		Filler,
		Refinery,
		Other
	}

	/// <summary>
	/// One building of a chain: its name, the member who builds it (0 = the bot itself), its footprint, the exit cells that stay free, how far from a building
	/// it may stand, and whether it carries the next one (gives build area to others: false for OnlyAllowPlacementFromSelf).
	/// </summary>
	public readonly record struct CrawlPieceCA(string Name, int Builder, CrawlKindCA Kind, CVec[] Tiles, CVec[] Exits, CVec Dims, int Reach, bool GivesArea);

	/// <summary>One building of a planned path. Progress in 1/16 cells beyond the building it stands beside; gap in free cells.</summary>
	public readonly record struct CrawlPlannedCA(CrawlPieceCA Piece, CPos Cell, long Progress, int Gap, bool Lost)
	{
		public PlaceAnywhereCA.Rect Rect => new(Cell.X, Cell.Y, Piece.Dims.X, Piece.Dims.Y);
	}

	/// <summary>
	/// A standing building that gives build area. SelfOnly = OnlyAllowPlacementFromSelf: the engine counts it only for buildings it produced itself.
	/// Produces = it is the producer of its owner's pieces.
	/// </summary>
	public readonly record struct CrawlProviderCA(PlaceAnywhereCA.Rect Rect, int Owner, bool SelfOnly, bool Produces);

	/// <summary>The best refinery site of the goal: the refinery's footprint, the ground kept free for it, its reach, and the member who builds it.</summary>
	public readonly record struct CrawlRefSiteCA(PlaceAnywhereCA.Rect Site, PlaceAnywhereCA.Rect Kept, int Reach, int Builder);

	/// <summary>
	/// CRAWL-PATH5-01 and TEAM-CRAWL-01 (USER 12-25: five buildings ahead with their real footprints; allied bots crawl as one chain; row crawl_path5_01): the pure rules.
	/// No world access and no random draw. The path is laid piece by piece toward one goal. Each piece takes the first legal cell in the order of the spread score
	/// (CrawlSpreadCA.Score) beside a building that carries its builder (the last such piece of the path, else the standing buildings nearest to the goal), at least one
	/// cell forward of that building. A piece with no cell is skipped and goes back to the forecast: the chain waits for nobody. All cells are scored by arithmetic first,
	/// so the world is asked for few of them. A path that brings the refinery site into reach, reaches the goal or holds every piece is taken at once; after a dead end the
	/// next first cell is tried, up to <see cref="Firsts"/>, and then the path that came nearest to the goal stands.
	/// The refinery of the site is never one of the pieces: no piece may cover the kept ground. What hangs on standing buildings only (BaseProvider range and Ready, real
	/// buildings on the ground) is part of the caller's legal test.
	/// </summary>
	public sealed class CrawlPathPass
	{
		/// <summary>First cells tried before the best dead end is taken.</summary>
		public const int Firsts = 4;

		/// <summary>Standing buildings one piece looks around: the nearest to the goal. It bounds the cells of one list, however many bases the team has.</summary>
		public const int Front = 8;

		/// <summary>
		/// Groups of standing buildings the first piece may look around, nearest first: the next group only when the one before gave it no legal cell
		/// (a cliff or water in front).
		/// </summary>
		public const int Windows = 3;

		/// <summary>Cells scored in one step before it ends. A list that was begun is finished, so a step can pass this by one list.</summary>
		public const int ScoredPerStep = 2000;

		readonly record struct Spot(CPos Cell, long Progress, int Gap, long Score, int Distance);

		readonly IReadOnlyList<CrawlPieceCA> pieces;
		readonly IReadOnlyList<CrawlProviderCA> providers;
		readonly CrawlRefSiteCA? site;
		readonly CrawlGoalCA goal;
		readonly int goalReach, progressWeight, gapWeight, minGap;
		readonly Func<int, int, bool> gives;
		readonly Func<CPos, bool> onMap;

		// The buildings of the whole team, then the pieces of the path being laid.
		readonly List<PlaceAnywhereCA.Rect> standing;
		readonly int ownCount;
		readonly List<CrawlPlannedCA> path = new();
		readonly List<int> skipped = new();

		// Buffers of one list, reused.
		readonly List<(PlaceAnywhereCA.Rect Rect, long Distance)> around = new();
		readonly List<PlaceAnywhereCA.Rect> nearby = new();
		readonly HashSet<CPos> seen = new();
		readonly List<Spot> firstSpots = new();
		readonly List<Spot> laterSpots = new();

		List<Spot> spots;
		bool listed, firstListed, carried, deadEnd, done;
		int window, carriers;
		int index, next, edge;
		int firstIndex, firstNext, firstSkipped, firstsTried, bestEdge;
		Spot? lostSpot;

		/// <summary>The best path found so far; the answer once <see cref="Step"/> returned false. Empty = no piece has a cell forward.</summary>
		public IReadOnlyList<CrawlPlannedCA> Path { get; private set; } = Array.Empty<CrawlPlannedCA>();

		/// <summary>The pieces (index in the list given) that found no cell in that path: back to the forecast.</summary>
		public IReadOnlyList<int> Skipped { get; private set; } = Array.Empty<int>();

		/// <summary>The path brings the refinery site into build reach (no site: it reaches the goal).</summary>
		public bool Served { get; private set; }

		public int DeadEnds { get; private set; }
		public int Tested { get; private set; }
		public int LastTested { get; private set; }
		public int LastScored { get; private set; }

		/// <summary>The group of standing buildings the first piece was laid beside, from 0.</summary>
		public int Window => window;

		readonly HashSet<int> uncarried = new();

		/// <summary>Whether a skipped piece had something to stand beside: false = nothing carries it, true = it found no cell.</summary>
		public bool WasCarried(int piece) => !uncarried.Contains(piece);

		/// <param name="pieces">The buildings to lay, in the order they are expected to be finished.</param>
		/// <param name="providers">The standing buildings that give build area.</param>
		/// <param name="own">The buildings of the whole team; the gap is measured to them.</param>
		/// <param name="site">The refinery site: no piece may cover its kept ground.</param>
		/// <param name="gives">Whether a building of the first member gives build area to the second (allies: the lobby option). Not asked for one and the same member.</param>
		public CrawlPathPass(IReadOnlyList<CrawlPieceCA> pieces, CrawlGoalCA goal, int goalReach, IReadOnlyList<CrawlProviderCA> providers,
			IReadOnlyList<PlaceAnywhereCA.Rect> own, CrawlRefSiteCA? site, int progressWeight, int gapWeight, int minGap,
			Func<int, int, bool> gives, Func<CPos, bool> onMap)
		{
			this.pieces = pieces;
			this.goal = goal;
			this.goalReach = goalReach;
			this.providers = providers;
			this.site = site;
			this.progressWeight = progressWeight;
			this.gapWeight = gapWeight;
			this.minGap = minGap;
			this.gives = gives;
			this.onMap = onMap;
			standing = new List<PlaceAnywhereCA.Rect>(own);
			ownCount = standing.Count;
			edge = goal.Before;
			done = pieces.Count == 0 || providers.Count == 0 || CrawlSpreadCA.Reached(goal.Before, goalReach) || SiteInReach();
		}

		public static bool Overlaps(PlaceAnywhereCA.Rect a, PlaceAnywhereCA.Rect b) =>
			a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;

		/// <summary>Whether a standing building gives build area to this member's pieces (engine: Building.AnyGivesBuildableArea).</summary>
		public static bool Carries(in CrawlProviderCA provider, int builder, Func<int, int, bool> gives) =>
			provider.SelfOnly ? provider.Produces && provider.Owner == builder : provider.Owner == builder || gives(provider.Owner, builder);

		/// <summary>Whether a planned piece will give build area to this member's pieces.</summary>
		public static bool Carries(in CrawlPieceCA piece, int builder, Func<int, int, bool> gives) =>
			piece.GivesArea && (piece.Builder == builder || gives(piece.Builder, builder));

		/// <summary>Reach counts cells between footprints: reach 3 allows two free cells.</summary>
		public static bool InReach(PlaceAnywhereCA.Rect carrier, PlaceAnywhereCA.Rect building, int reach) => CrawlSpreadCA.Gap(carrier, building) < reach;

		static PlaceAnywhereCA.Rect RectOf(CPos cell, CVec dims) => new(cell.X, cell.Y, dims.X, dims.Y);

		// Two copies of one type for one member: what found no cell for the first finds none for the second.
		static bool SamePiece(in CrawlPieceCA a, in CrawlPieceCA b) => a.Builder == b.Builder && a.Name == b.Name;

		bool SiteInReach()
		{
			if (site is not CrawlRefSiteCA s)
				return false;

			foreach (var provider in providers)
				if (Carries(provider, s.Builder, gives) && InReach(provider.Rect, s.Site, s.Reach))
					return true;

			foreach (var laid in path)
				if (Carries(laid.Piece, s.Builder, gives) && InReach(laid.Rect, s.Site, s.Reach))
					return true;

			return false;
		}

		int DistanceSq(in CrawlPieceCA piece, CPos cell)
		{
			var nearest = int.MaxValue;
			foreach (var tile in piece.Tiles)
				nearest = Math.Min(nearest, (cell + tile - goal.Cell).LengthSquared);

			return nearest;
		}

		// What the next piece may stand beside: the last piece of the path that carries its builder, else the standing buildings that do, the nearest to the goal first.
		void FindAround(int builder)
		{
			around.Clear();
			for (var i = path.Count - 1; i >= 0; i--)
				if (Carries(path[i].Piece, builder, gives))
				{
					around.Add((path[i].Rect, CrawlSpreadCA.DistanceSq(path[i].Rect, goal.Cell)));
					return;
				}

			var skip = path.Count == 0 ? Front * window : 0;
			var last = skip + Front;
			carriers = 0;
			foreach (var provider in providers)
			{
				if (!Carries(provider, builder, gives))
					continue;

				carriers++;
				var distance = CrawlSpreadCA.DistanceSq(provider.Rect, goal.Cell);
				var at = around.Count;
				while (at > 0 && around[at - 1].Distance > distance)
					at--;

				if (at >= last)
					continue;

				around.Insert(at, (provider.Rect, distance));
				if (around.Count > last)
					around.RemoveAt(last);
			}

			around.RemoveRange(0, Math.Min(skip, around.Count));
		}

		// The buildings a cell of this list can come near to. FreeGap counts up to the reach only, so the others change no gap.
		void FindNearby(in CrawlPieceCA piece)
		{
			nearby.Clear();
			var far = 2 * piece.Reach + Math.Max(piece.Dims.X, piece.Dims.Y);
			foreach (var building in standing)
				foreach (var near in around)
					if (CrawlSpreadCA.Gap(building, near.Rect) < far)
					{
						nearby.Add(building);
						break;
					}
		}

		// Every forward cell for one piece, best score first. The score counts whole 1/16 cells, so far from the goal a cell or two beside the straight line score the same as the
		// cell on it: such a tie goes to the cell that is really nearer to the goal. Only then to the smaller Y and the smaller X.
		void Rank(List<Spot> into)
		{
			into.Clear();
			var piece = pieces[index];
			FindAround(piece.Builder);
			carried = around.Count > 0;
			if (!carried)
				return;

			FindNearby(piece);
			seen.Clear();
			var before = CrawlSpreadCA.Length(around[0].Distance);
			foreach (var near in around)
			{
				var area = PlaceAnywhereCA.CandidateRect(near.Rect.X, near.Rect.Y, near.Rect.W, near.Rect.H, piece.Dims.X, piece.Dims.Y, piece.Reach);
				for (var y = area.Y; y < area.Y + area.H; y++)
					for (var x = area.X; x < area.X + area.W; x++)
					{
						var cell = new CPos(x, y);
						if (!onMap(cell) || !seen.Add(cell))
							continue;

						LastScored++;
						var distance = DistanceSq(piece, cell);
						var progress = before - CrawlSpreadCA.Length(distance);
						if (progress < CrawlSpreadCA.Unit)
							continue;

						var rect = RectOf(cell, piece.Dims);
						if (site is CrawlRefSiteCA s && Overlaps(rect, s.Kept))
							continue;

						if (!Clear(piece, cell, rect))
							continue;

						var gap = CrawlSpreadCA.FreeGap(rect, nearby, piece.Reach);
						into.Add(new Spot(cell, progress, gap, CrawlSpreadCA.Score(progress, gap, progressWeight, gapWeight), distance));
					}
			}

			into.Sort(static (a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score)
				: a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance)
				: a.Cell.Y != b.Cell.Y ? a.Cell.Y.CompareTo(b.Cell.Y) : a.Cell.X.CompareTo(b.Cell.X));
		}

		// The pieces of this path are not in the world yet, so their ground, their free ring and their exits are checked here. Real buildings are the world test's part.
		bool Clear(in CrawlPieceCA piece, CPos cell, PlaceAnywhereCA.Rect rect)
		{
			foreach (var laid in path)
				if (Overlaps(rect, laid.Rect) || CrawlSpreadCA.Gap(rect, laid.Rect) < minGap ||
					CrawlSpotsCA.AnyIn(laid.Piece.Exits, laid.Cell, rect) || CrawlSpotsCA.AnyIn(piece.Exits, cell, laid.Rect))
					return false;

			return true;
		}

		/// <summary>
		/// One step: at most <paramref name="tests"/> calls of <paramref name="legal"/>. True = another step is needed. <paramref name="legal"/> gets the index of the piece
		/// and tests for that piece's builder: a piece beside a planned one is not in reach of a real building yet, so only its ground can be asked for.
		/// A cell where a building was just lost (<paramref name="lost"/>) is taken only when no other cell of that piece is legal.
		/// </summary>
		public bool Step(int tests, Func<int, CPos, bool> legal, Func<CPos, bool> lost)
		{
			LastTested = 0;
			LastScored = 0;
			while (!done)
			{
				if (!listed)
				{
					if (LastScored >= ScoredPerStep)
						return true;

					BeginPiece();
				}

				while (next < spots.Count)
				{
					if (LastTested >= Math.Max(1, tests))
						return true;

					var spot = spots[next++];
					LastTested++;
					Tested++;
					if (!legal(index, spot.Cell))
						continue;

					if (lost(spot.Cell))
					{
						lostSpot ??= spot;
						continue;
					}

					Lay(spot, false);
					break;
				}

				if (done || !listed)
					continue;

				if (lostSpot is Spot kept)
					Lay(kept, true);
				else
					NoCell();
			}

			return false;
		}

		void BeginPiece()
		{
			lostSpot = null;
			listed = true;
			if (path.Count > 0)
			{
				Rank(laterSpots);
				spots = laterSpots;
				next = 0;
				return;
			}

			// Back at the first piece: go on behind the first cell tried last.
			if (!firstListed)
			{
				Rank(firstSpots);
				firstListed = true;
				firstNext = 0;
			}

			spots = firstSpots;
			next = firstNext;
		}

		void Lay(in Spot spot, bool wasLost)
		{
			var piece = pieces[index];
			if (path.Count == 0)
			{
				firstsTried++;
				firstNext = next;
				firstIndex = index;
				firstSkipped = skipped.Count;
			}

			path.Add(new CrawlPlannedCA(piece, spot.Cell, spot.Progress, spot.Gap, wasLost));
			standing.Add(RectOf(spot.Cell, piece.Dims));
			edge = Math.Min(edge, DistanceSq(piece, spot.Cell));
			index++;
			listed = false;
			var reached = CrawlSpreadCA.Reached(edge, goalReach);
			var served = site == null ? reached : SiteInReach();
			if (served || reached)
				EndPath(true, served);
			else if (index == pieces.Count)
				EndPath(!deadEnd, false);
		}

		void NoCell()
		{
			// Every first cell was tried: the best dead end stands.
			if (path.Count == 0 && firstsTried > 0)
			{
				done = true;
				return;
			}

			// The nearest buildings may all stand at a cliff: the first piece looks around the next group before it is skipped.
			if (path.Count == 0 && carried && window + 1 < Windows && carriers > Front * (window + 1))
			{
				window++;
				listed = firstListed = false;
				return;
			}

			// No path can lay a piece nobody carries, so it makes no dead end. Nor does a piece skipped before the first one was laid: another first cell does not help it.
			deadEnd |= carried && path.Count > 0;
			do
			{
				if (!carried)
					uncarried.Add(index);

				skipped.Add(index++);
			}
			while (index < pieces.Count && SamePiece(pieces[index], pieces[index - 1]));

			listed = false;
			firstListed &= path.Count > 0;
			if (path.Count == 0)
				window = 0;

			if (index < pieces.Count)
				return;

			if (path.Count > 0)
				EndPath(!deadEnd, false);
			else
			{
				Skipped = skipped.ToArray();
				done = true;
			}
		}

		void EndPath(bool complete, bool served)
		{
			if (!complete)
				DeadEnds++;

			if (complete || Path.Count == 0 || edge < bestEdge || (edge == bestEdge && path.Count < Path.Count))
			{
				Path = path.ToArray();
				Skipped = skipped.ToArray();
				Served = served;
				bestEdge = edge;
			}

			if (complete || firstsTried >= Firsts)
			{
				done = true;
				return;
			}

			path.Clear();
			standing.RemoveRange(ownCount, standing.Count - ownCount);
			skipped.RemoveRange(firstSkipped, skipped.Count - firstSkipped);
			index = firstIndex;
			edge = goal.Before;
			deadEnd = false;
			listed = false;
		}
	}

	/// <summary>A cell that is legal but takes ground of the plan: the first spot it takes from, and whether every such spot belongs to the asking member.</summary>
	public readonly record struct CrawlOpeningCA(CPos Cell, int Spot, bool Own);

	/// <summary>
	/// The reserved ground of a plan (USER 12-25: no other building and no defence on the spots of the next five). A spot is the footprint, its exits and one free
	/// cell all round. Pure rules; who asks and when is the caller's part.
	/// </summary>
	public static class CrawlSpotsCA
	{
		public static bool Within(PlaceAnywhereCA.Rect rect, CPos cell) =>
			cell.X >= rect.X && cell.X < rect.X + rect.W && cell.Y >= rect.Y && cell.Y < rect.Y + rect.H;

		public static bool AnyIn(CVec[] offsets, CPos cell, PlaceAnywhereCA.Rect rect)
		{
			foreach (var offset in offsets)
				if (Within(rect, cell + offset))
					return true;

			return false;
		}

		static bool InSpot(in CrawlPlannedCA spot, CPos cell)
		{
			var r = spot.Rect;
			return Within(new PlaceAnywhereCA.Rect(r.X - 1, r.Y - 1, r.W + 2, r.H + 2), cell) || Array.IndexOf(spot.Piece.Exits, cell - spot.Cell) >= 0;
		}

		/// <summary>The planned piece this building is: same builder, same type, same top-left cell. -1 = none.</summary>
		public static int PieceAt(IReadOnlyList<CrawlPlannedCA> plan, in CrawlPieceCA building, CPos cell)
		{
			for (var i = 0; i < plan.Count; i++)
				if (plan[i].Cell == cell && plan[i].Piece.Builder == building.Builder && plan[i].Piece.Name == building.Name)
					return i;

			return -1;
		}

		/// <summary>The building at this cell stands on the spot's footprint only, and its exits stay on the spot.</summary>
		public static bool Fits(in CrawlPieceCA building, CPos cell, in CrawlPlannedCA spot)
		{
			foreach (var tile in building.Tiles)
				if (Array.IndexOf(spot.Piece.Tiles, cell + tile - spot.Cell) < 0)
					return false;

			foreach (var exit in building.Exits)
				if (!InSpot(spot, cell + exit))
					return false;

			return true;
		}

		static bool Takes(in CrawlPieceCA building, CPos cell, in CrawlPlannedCA spot)
		{
			// A filler only holds the ground: any building the spread rule handles may stand there.
			if (spot.Piece.Kind == CrawlKindCA.Filler && building.Kind != CrawlKindCA.Other && Fits(building, cell, spot))
				return false;

			foreach (var tile in building.Tiles)
				if (InSpot(spot, cell + tile))
					return true;

			return AnyIn(building.Exits, cell, spot.Rect);
		}

		/// <summary>What the building at this cell would take from the plan. Null = the cell is open to it.</summary>
		public static CrawlOpeningCA? Taken(IReadOnlyList<CrawlPlannedCA> plan, in CrawlPieceCA building, CPos cell)
		{
			if (PieceAt(plan, building, cell) >= 0)
				return null;

			var first = -1;
			var own = true;
			for (var i = 0; i < plan.Count; i++)
			{
				if (!Takes(building, cell, plan[i]))
					continue;

				if (first < 0)
					first = i;

				own &= plan[i].Piece.Builder == building.Builder;
			}

			return first < 0 ? null : new CrawlOpeningCA(cell, first, own);
		}

		/// <summary>The refinery site is closed to everything but the refinery of the member it is kept for.</summary>
		public static bool OnSite(in CrawlRefSiteCA site, in CrawlPieceCA building, PlaceAnywhereCA.Rect rect) =>
			(building.Kind != CrawlKindCA.Refinery || building.Builder != site.Builder) && CrawlPathPass.Overlaps(rect, site.Kept);

		/// <summary>Which spot gives way when a finished building finds no other legal cell: its own member's before the team's, then the farthest one.</summary>
		public static bool Better(in CrawlOpeningCA a, in CrawlOpeningCA b) => a.Own != b.Own ? a.Own : a.Spot > b.Spot;

		/// <summary>The plan after a spot was opened: it ends before that spot.</summary>
		public static CrawlPlannedCA[] Cut(IReadOnlyList<CrawlPlannedCA> plan, int spot)
		{
			var kept = new CrawlPlannedCA[Math.Clamp(spot, 0, plan.Count)];
			for (var i = 0; i < kept.Length; i++)
				kept[i] = plan[i];

			return kept;
		}

		/// <summary>
		/// A finished building whose own spot is not usable yet takes the nearest usable spot before it that it fits on, so nothing is planned again. The piece that stood there
		/// moves to the free spot; if it does not fit, that spot stays reserved as a filler and the piece waits for the next plan. The plan ends before the first later piece
		/// that nothing carries any more (another builder, no build area, a smaller footprint). Null = no such spot.
		/// <paramref name="usable"/> is the full legal test for the finished building, for its own builder, at that spot's cell.
		/// </summary>
		public static CrawlPlannedCA[] Trade(IReadOnlyList<CrawlPlannedCA> plan, int own, IReadOnlyList<CrawlProviderCA> providers,
			Func<int, int, bool> gives, Func<int, bool> usable)
		{
			var ready = plan[own];
			for (var i = 0; i < own; i++)
			{
				var other = plan[i];
				if (!Fits(ready.Piece, other.Cell, other) || !usable(i))
					continue;

				var traded = Cut(plan, plan.Count);
				traded[i] = other with { Piece = ready.Piece };
				traded[own] = ready with { Piece = Fits(other.Piece, ready.Cell, ready) ? other.Piece : ready.Piece with { Kind = CrawlKindCA.Filler } };
				for (var j = i + 1; j < traded.Length; j++)
					if (!Carried(traded, j, providers, gives))
						return Cut(traded, j);

				return traded;
			}

			return null;
		}

		/// <summary>Whether piece `at` stands in reach of a standing building or an earlier piece that carries its builder.</summary>
		public static bool Carried(IReadOnlyList<CrawlPlannedCA> plan, int at, IReadOnlyList<CrawlProviderCA> providers, Func<int, int, bool> gives)
		{
			var piece = plan[at].Piece;
			var rect = plan[at].Rect;
			for (var i = at - 1; i >= 0; i--)
				if (CrawlPathPass.Carries(plan[i].Piece, piece.Builder, gives) && CrawlPathPass.InReach(plan[i].Rect, rect, piece.Reach))
					return true;

			foreach (var provider in providers)
				if (CrawlPathPass.Carries(provider, piece.Builder, gives) && CrawlPathPass.InReach(provider.Rect, rect, piece.Reach))
					return true;

			return false;
		}
	}
}
