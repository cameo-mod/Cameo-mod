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
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// HARASS-LANES S1+S2 (design 47b71876, S0 be8f7576; row raid_lanes_pick): the world half of the single raid lane owner. The pure rules are
	/// Squads/RaidLanes.cs.
	/// <list type="bullet">
	/// <item>Lane set: built once per (own start, enemy start) at the first bot ticks (spread over ticks before <see cref="RaidLaneWarmLastTick"/>, PERF RULE:
	/// no spike after tick 10) from public map data only (terrain, bounds, the public start positions), never from an actor. Cached per World, so a
	/// personality switch reuses it. Candidates: the wide-exclusion abstract routes (AIUtils.FindDistinctRoutesWide) and TankSneak's two ring arcs,
	/// deduped by bucket overlap.</item>
	/// <item>Pick: one draw from the per-bot stream keyed nameof(RaidLanes), a stream of its own (no other module's draws move, nothing from the shared world random).
	/// Exposure is the seat's own remembered threat (the merged threat grid TankSneak already reads), never a hidden actor. Recency comes from the
	/// per-World raid board: this seat's own uses and its allies' (team hivemind, observation only: an enemy's entries are never read).</item>
	/// <item>Users: Guerrilla, Harass and InfantryRush squads (GroundUnitsAttackMoveStateCA) and the TankSneak play. Switch off = none of this runs.</item>
	/// </list>
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		// Structural constants of the lane geometry (not behaviour): the overlap buckets, the exposure sample spacing and the last warm-up tick.
		const int RaidLaneBucketCells = 4;
		const int RaidLaneSampleStep = 4;
		const int RaidLaneWarmLastTick = 8;

		static readonly ConditionalWeakTable<World, Dictionary<RaidLaneSetKey, RaidLaneSet>> RaidLaneSets = new();
		static readonly ConditionalWeakTable<World, RaidLaneBoard> RaidLaneBoards = new();

		AblationLatch ablateRaidLanes;
		RaidLaneBook raidLaneBook;

		/// <summary>The lane pick is used (Info switch and the DEV row raid_lanes_pick). Off = the old Guerrilla/Harass routes and the old TankSneak arc.</summary>
		internal bool RaidLanesOn => Info.RaidLanesPick && !ablateRaidLanes.Off(Player, AblationIds.RaidLanes);

		internal readonly record struct RaidLaneSetKey(CPos From, CPos To, string Locomotor, int EndRadius, int OverlapMaxPct, int LaneMax, int Inset, int Step, int EdgeCells);

		/// <summary>One static lane: its waypoints (map cells), the densified samples the exposure reads, the overlap buckets and its static features.</summary>
		internal sealed class RaidLane
		{
			public readonly CPos[] Waypoints;
			public readonly (int X, int Y)[] Points;
			public readonly (int X, int Y)[] Samples;
			public readonly int[] Buckets;
			public readonly int Length;
			public readonly double Edge;
			public readonly bool Arc;
			public int OverlapPct;

			public RaidLane(CPos[] waypoints, (int X, int Y)[] points, (int X, int Y)[] samples, int[] buckets, int length, double edge, bool arc)
			{
				Waypoints = waypoints;
				Points = points;
				Samples = samples;
				Buckets = buckets;
				Length = length;
				Edge = edge;
				Arc = arc;
			}
		}

		internal sealed class RaidLaneSet
		{
			public readonly List<RaidLane> Lanes = new();
			public long BuildMs;
		}

		/// <summary>The per-bot state: the warm-up cursor, the reference locomotor and the exposure cache (per enemy start and lane, at least 50 ticks).</summary>
		sealed class RaidLaneBook
		{
			public bool Warmed;
			public bool LocomotorSearched;
			public int NextStart;
			public Locomotor Locomotor;
			public readonly Dictionary<(CPos Start, int Lane), (int Tick, long Sum)> Exposure = new();
		}

		/// <summary>One raid that took a lane: who, when, and the lane's buckets (the geometry allies compare their own lanes with).</summary>
		internal readonly record struct RaidLaneUse(Player Owner, int Tick, int[] Buckets);

		/// <summary>The per-World raid board (team hivemind channel for raids): every seat publishes its own lane uses; a seat reads its own and its allies'.</summary>
		internal sealed class RaidLaneBoard
		{
			public readonly List<RaidLaneUse> Uses = new();
		}

		RaidLanes.Priors RaidLanePriors() => RaidLanes.Priors.FromInfo(Info.RaidLaneThetaLen, Info.RaidLaneThetaEdge, Info.RaidLaneThetaExposure, Info.RaidLaneThetaMain,
			Info.RaidLaneThetaRepeat, Info.RaidLaneThetaAlly, Info.RaidLaneTemperature, Info.RaidLaneExploreFloorPct);

		// The reference locomotor of the lane geometry, as TacticalMap picks its topology locomotor: the named one, else the first ground locomotor.
		Locomotor RaidLaneLocomotor()
		{
			var locomotors = World.WorldActor.TraitsImplementing<Locomotor>().ToList();
			Locomotor found = null;
			if (!string.IsNullOrEmpty(Info.RaidLaneLocomotor))
				found = locomotors.FirstOrDefault(l => l.Info.Name == Info.RaidLaneLocomotor);

			return found ?? locomotors.FirstOrDefault(l => l.Info.TerrainSpeeds.Values.Any(t => t.Cost < short.MaxValue));
		}

		RaidLaneSetKey RaidLaneKey(CPos enemyStart) => new(Player.HomeLocation, enemyStart, raidLaneBook?.Locomotor?.Info.Name ?? string.Empty,
			Info.RaidLaneEndRadius, Info.RaidLaneOverlapMaxPct, Info.RaidLaneMax, Info.TankSneakRingInset, Info.TankSneakRingStep, Info.RaidLaneEdgeCells);

		/// <summary>
		/// Called from BotTickBody while the switch is on: builds the lane sets of this seat's start pairs, spread over the ticks before RaidLaneWarmLastTick
		/// (Fable F2: on a later first tick, one pair per bot tick, never a burst; a pair not built yet gives a null set and the caller runs the old route code).
		/// A pair another instance of this seat already built (a personality switch) is reused, not rebuilt.
		/// </summary>
		void RaidLanesWarm()
		{
			raidLaneBook ??= new RaidLaneBook();
			if (raidLaneBook.Warmed)
				return;

			if (!raidLaneBook.LocomotorSearched)
			{
				raidLaneBook.LocomotorSearched = true;
				raidLaneBook.Locomotor = RaidLaneLocomotor();
			}

			var starts = InfantryRushStarts();
			var now = World.WorldTick;
			var remaining = starts.Count - raidLaneBook.NextStart;
			var budget = now >= RaidLaneWarmLastTick ? Math.Min(1, remaining) : (remaining + (RaidLaneWarmLastTick - now) - 1) / (RaidLaneWarmLastTick - now);
			var sets = RaidLaneSets.GetValue(World, _ => new Dictionary<RaidLaneSetKey, RaidLaneSet>());
			for (var n = 0; n < budget && raidLaneBook.NextStart < starts.Count; n++)
			{
				var start = starts[raidLaneBook.NextStart++];
				var key = RaidLaneKey(start);
				if (!sets.TryGetValue(key, out var set))
				{
#if CAMEO_DEV_LOGGING
					var watch = Stopwatch.StartNew();
#endif
					set = raidLaneBook.Locomotor == null ? new RaidLaneSet() : BuildRaidLaneSet(raidLaneBook.Locomotor, Player.HomeLocation, start);
#if CAMEO_DEV_LOGGING
					set.BuildMs = watch.ElapsedMilliseconds;
#endif
					sets[key] = set;
				}

				RaidLaneSetRow(start, set);
			}

			if (raidLaneBook.NextStart >= starts.Count)
				raidLaneBook.Warmed = true;
		}

		RaidLaneSet RaidLaneSetFor(CPos enemyStart)
		{
			if (raidLaneBook == null || !raidLaneBook.Warmed || !RaidLaneSets.TryGetValue(World, out var sets))
				return null;

			return sets.TryGetValue(RaidLaneKey(enemyStart), out var set) ? set : null;
		}

		/// <summary>The public start position (mpspawn, minus own and allied homes) nearest to a cell; ties go to the lower list index.</summary>
		bool RaidLaneEnemyStartNear(CPos cell, out CPos start)
		{
			start = default;
			var best = long.MaxValue;
			var found = false;
			foreach (var s in InfantryRushStarts())
			{
				var d = (long)(s.X - cell.X) * (s.X - cell.X) + (long)(s.Y - cell.Y) * (s.Y - cell.Y);
				if (d < best)
				{
					best = d;
					start = s;
					found = true;
				}
			}

			return found;
		}

		RaidLaneSet BuildRaidLaneSet(Locomotor locomotor, CPos from, CPos to)
		{
			var set = new RaidLaneSet();
			var map = World.Map;
			var b = map.Bounds;
			var laneMax = Math.Max(1, Info.RaidLaneMax);

			// Candidate order decides who survives the dedupe: the shortest route, then the two ring arcs (the edge identity), then the other routes.
			var routes = AIUtils.FindDistinctRoutesWide(World, locomotor, from, to, laneMax + 2, Info.RaidLaneEndRadius);
			var candidates = new List<(List<CPos> Cells, bool Arc)>();
			if (routes.Count > 0)
				candidates.Add((RaidLaneWithEnds(routes[0], from, to), false));

			var ring = TankSneak.Ring(b.Left, b.Top, b.Right - 1, b.Bottom - 1, Math.Max(1, Info.TankSneakRingInset), Math.Max(2, Info.TankSneakRingStep));
			if (ring.Count >= 4)
			{
				var ringFrom = TankSneak.Nearest(ring, from.X, from.Y);
				var ringTo = TankSneak.Nearest(ring, to.X, to.Y);
				for (var direction = 0; direction < 2; direction++)
				{
					var cells = new List<CPos> { from };
					foreach (var p in TankSneak.Arc(ring, ringFrom, ringTo, direction == 0))
					{
						var c = new CPos(p.X, p.Y);
						if (map.Contains(c) && locomotor.MovementCostForCell(c) != PathGraph.MovementCostForUnreachableCell)
							cells.Add(c);
					}

					cells.Add(to);
					candidates.Add((cells, true));
				}
			}

			for (var i = 1; i < routes.Count; i++)
				candidates.Add((RaidLaneWithEnds(routes[i], from, to), false));

			var lanes = new List<RaidLane>(candidates.Count);
			var buckets = new List<int[]>(candidates.Count);
			foreach (var c in candidates)
			{
				var lane = MakeRaidLane(c.Cells, c.Arc, b.Left, b.Top, b.Right, b.Bottom, Info.RaidLaneEdgeCells);
				lanes.Add(lane);
				buckets.Add(lane.Buckets);
			}

			foreach (var k in RaidLanes.Dedupe(buckets, Info.RaidLaneOverlapMaxPct, laneMax))
				set.Lanes.Add(lanes[k]);

			// The largest overlap of each kept lane with another kept lane (DEV row only).
			foreach (var lane in set.Lanes)
				foreach (var other in set.Lanes)
					if (!ReferenceEquals(lane, other))
						lane.OverlapPct = Math.Max(lane.OverlapPct, RaidLanes.OverlapPct(lane.Buckets, other.Buckets));

			return set;
		}

		static List<CPos> RaidLaneWithEnds(List<CPos> route, CPos from, CPos to)
		{
			var cells = new List<CPos>(route.Count + 2);
			if (route.Count == 0 || route[0] != from)
				cells.Add(from);

			cells.AddRange(route);
			if (cells[cells.Count - 1] != to)
				cells.Add(to);

			return cells;
		}

		static (int X, int Y)[] RaidLanePoints(IReadOnlyList<CPos> cells)
		{
			var points = new (int X, int Y)[cells.Count];
			for (var i = 0; i < points.Length; i++)
				points[i] = (cells[i].X, cells[i].Y);

			return points;
		}

		static (int X, int Y)[] RaidLaneSamples(List<(int X, int Y)> dense)
		{
			var samples = new List<(int X, int Y)>(dense.Count / RaidLaneSampleStep + 1);
			for (var i = 0; i < dense.Count; i += RaidLaneSampleStep)
				samples.Add(dense[i]);

			return samples.ToArray();
		}

		static RaidLane MakeRaidLane(List<CPos> cells, bool arc, int left, int top, int right, int bottom, int edgeCells)
		{
			var points = RaidLanePoints(cells);
			var dense = RaidLanes.Densify(points);
			return new RaidLane(cells.ToArray(), points, RaidLaneSamples(dense), RaidLanes.Buckets(dense, RaidLaneBucketCells), RaidLanes.PathLength(points),
				RaidLanes.EdgeFraction(dense, left, top, right, bottom, edgeCells), arc);
		}

		/// <summary>The remembered threat summed over a lane's samples (the merged threat grid: own shroud and threat memory), cached per lane for at least 50 ticks.</summary>
		long RaidLaneExposure(CPos enemyStart, int index, RaidLane lane, int now)
		{
			var key = (enemyStart, index);
			if (raidLaneBook.Exposure.TryGetValue(key, out var cached) && now - cached.Tick < Math.Max(50, Info.RaidLaneExposureCacheTicks))
				return cached.Sum;

			var sum = RaidLaneExposureOf(lane.Samples);
			raidLaneBook.Exposure[key] = (now, sum);
			return sum;
		}

		long RaidLaneExposureOf(IReadOnlyList<(int X, int Y)> samples)
		{
			long sum = 0;
			foreach (var p in samples)
				sum += TankSneakExposure(new CPos(p.X, p.Y));

			return sum;
		}

		// Recency is already sampled into each candidate. The caller owns the sole commit.
		public static int PickSneakLane(IReadOnlyList<RaidLanes.Features> candidates, RaidLanes.Priors priors,
			Func<int, int> draw, out double[] probabilities)
		{
			probabilities = RaidLanes.Probabilities(candidates, priors);
			return RaidLanes.Pick(probabilities, draw);
		}

		/// <summary>The own and allied raid recency of a lane: every board use, weighted by its bucket overlap with the lane and decayed by its age. Enemy uses are never read.</summary>
		(double Own, double Ally) RaidLaneRecency(int[] buckets, int now, RaidLaneBoard board = null)
		{
			double own = 0;
			double ally = 0;
			if (board == null && !RaidLaneBoards.TryGetValue(World, out board))
				return (own, ally);

			foreach (var use in board.Uses)
			{
				var mine = use.Owner == Player;
				if (!mine && (use.Owner == null || !use.Owner.IsAlliedWith(Player)))
					continue;

				var weight = RaidLanes.Decay(RaidLanes.OverlapPct(buckets, use.Buckets) / 100.0, now - use.Tick, Info.RaidLaneRecencyHalfLifeTicks);
				if (mine)
					own += weight;
				else
					ally += weight;
			}

			return (own, ally);
		}

		/// <summary>Publishes one lane use on the per-World board; uses older than eight half-lives are dropped.</summary>
		void RaidLaneRecordUse(int[] buckets, int now, RaidLaneBoard board = null)
		{
			board ??= RaidLaneBoards.GetValue(World, _ => new RaidLaneBoard());
			var horizon = 8L * Math.Max(1, Info.RaidLaneRecencyHalfLifeTicks);
			board.Uses.RemoveAll(u => now - u.Tick > horizon);
			board.Uses.Add(new RaidLaneUse(Player, now, buckets));
		}

		/// <summary>
		/// The walk of a raid on a lane: the waypoints after the one nearest the start, up to the one nearest the target, minus the cells the squad's own
		/// locomotor cannot enter, then the target cell. Blocked = the lane had waypoints in that window but the locomotor can enter none of them.
		/// </summary>
		List<CPos> RaidLaneWalk(RaidLane lane, Locomotor locomotor, CPos from, CPos to, out bool blocked)
		{
			blocked = false;
			var walk = new List<CPos>();
			var (start, end) = RaidLanes.Window(lane.Points, from.X, from.Y, to.X, to.Y);
			var inWindow = 0;
			if (start >= 0)
			{
				for (var i = start + 1; i <= end; i++)
				{
					inWindow++;
					var c = lane.Waypoints[i];
					if (!World.Map.Contains(c) || locomotor.MovementCostForCell(c) == PathGraph.MovementCostForUnreachableCell)
						continue;

					walk.Add(c);
				}
			}

			if (inWindow > 0 && walk.Count == 0)
				blocked = true;

			walk.Add(to);
			return walk;
		}

		string RaidLaneSource(SquadCA owner) => IsInfantryRushSquad(owner) ? "InfantryRush" : owner.Type == SquadCAType.Harass ? "Harass" : "Guerrilla";

		/// <summary>
		/// HARASS-LANES S1: the route of a Guerrilla, Harass or InfantryRush squad (the caller checks the switch and the squad type): the lane the squad
		/// already keeps for the target's enemy start, else a new seeded pick over the lanes the squad can walk. Null = no lane (sets not built yet, no
		/// public start, no walkable lane): the caller runs the old route code.
		/// </summary>
		internal List<CPos> RaidLaneRoute(SquadCA owner, Actor leader, Locomotor locomotor, CPos startCell, CPos targetCell)
		{
			if (locomotor == null || leader == null || !RaidLaneEnemyStartNear(targetCell, out var enemyStart))
				return null;

			var set = RaidLaneSetFor(enemyStart);
			if (set == null || set.Lanes.Count == 0)
				return null;

			// The squad keeps its lane (no flip-flop) while the target's enemy start is the same and the lane is walkable.
			if (owner.RaidLaneIndex >= 0 && owner.RaidLaneEnemyStart == enemyStart && owner.RaidLaneIndex < set.Lanes.Count)
			{
				var kept = RaidLaneWalk(set.Lanes[owner.RaidLaneIndex], locomotor, startCell, targetCell, out var keptBlocked);
				if (!keptBlocked)
				{
					owner.RaidGateSafe = null;
					return kept;
				}
			}

			// RL_launch_gate (Orchestrator ruling 12-13): an unsafe lane is not picked; the softmax runs over the lanes the launch gate found safe. The mask is
			// used once (this pick) and only for the same enemy start; if no safe lane is walkable from here, the pick falls back to every walkable lane.
			// Gate off: the mask is never written, so the loop below is the old one.
			var safe = owner.RaidGateSafe != null && owner.RaidGateEnemyStart == enemyStart && owner.RaidGateSafe.Length == set.Lanes.Count ? owner.RaidGateSafe : null;
			owner.RaidGateSafe = null;

			var now = World.WorldTick;
			var candidates = new List<int>(set.Lanes.Count);
			var walks = new List<List<CPos>>(set.Lanes.Count);
			for (var pass = safe != null ? 0 : 1; pass < 2 && candidates.Count == 0; pass++)
			{
				for (var i = 0; i < set.Lanes.Count; i++)
				{
					if (pass == 0 && !safe[i])
						continue;

					var walk = RaidLaneWalk(set.Lanes[i], locomotor, startCell, targetCell, out var blocked);
					if (blocked)
						continue;

					candidates.Add(i);
					walks.Add(walk);
				}
			}

			if (candidates.Count == 0)
			{
				owner.RaidLaneIndex = -1;
				return null;
			}

			var lengths = new int[candidates.Count];
			var sums = new long[candidates.Count];
			for (var k = 0; k < candidates.Count; k++)
			{
				var lane = set.Lanes[candidates[k]];
				lengths[k] = lane.Length;
				sums[k] = RaidLaneExposure(enemyStart, candidates[k], lane, now);
			}

			var lenRatio = RaidLanes.LenRatios(lengths);
			var exposure = RaidLanes.NormalizeExposure(sums);
			var features = new List<RaidLanes.Features>(candidates.Count);
			for (var k = 0; k < candidates.Count; k++)
			{
				var lane = set.Lanes[candidates[k]];
				var (own, ally) = RaidLaneRecency(lane.Buckets, now);

				// TODO(HARASS-LANES S3): mainOverlap needs a record of the route the own main army last used; none exists yet, so it reads 0.
				features.Add(new RaidLanes.Features(lenRatio[k], lane.Edge, exposure[k], 0.0, own, ally));
			}

			var probabilities = RaidLanes.Probabilities(features, RaidLanePriors());
			var choice = RaidLanes.Pick(probabilities, n => BotRng.For(Player, nameof(RaidLanes)).Next(n));
			if (choice < 0)
				return null;

			var laneIndex = candidates[choice];
			owner.RaidLaneEnemyStart = enemyStart;
			owner.RaidLaneIndex = laneIndex;
			RaidLaneRecordUse(set.Lanes[laneIndex].Buckets, now);
			RaidLaneRow(RaidLaneSource(owner), leader.ActorID, enemyStart, candidates.Count, choice, laneIndex, features[choice], probabilities);
			return walks[choice];
		}

		/// <summary>
		/// HARASS-LANES S2: the TankSneak arc through the lane pick (the caller checks the switch). Candidates: the play's two ring arcs (forward, backward)
		/// and the static lanes toward the destination's enemy start whose edge fraction is at least the RaidLaneSneakEdgeMinPct prior and that do not repeat either arc. Null = the
		/// caller keeps the old ChooseArc. Replaces ChooseArc's tie rule (zero exposure on both arcs: the shorter, then forward, every game).
		/// </summary>
		internal List<TankSneak.Pt> RaidLanesSneakArc(IReadOnlyList<TankSneak.Pt> ring, int from, int to, CPos leaderCell, CPos dest, EngineerJourney journey = null)
		{
			var forward = TankSneak.Arc(ring, from, to, true);
			if (forward.Count == 0)
				return null;

			var backward = TankSneak.Arc(ring, from, to, false);
			var options = new List<(int X, int Y)[]>
			{
				RaidLaneSneakPoints(forward),
				RaidLaneSneakPoints(backward)
			};

			var map = World.Map;
			var b = map.Bounds;
			var dense = new List<List<(int X, int Y)>>();
			var buckets = new List<int[]>();
			foreach (var o in options)
			{
				var d = RaidLanes.Densify(o);
				dense.Add(d);
				buckets.Add(RaidLanes.Buckets(d, RaidLaneBucketCells));
			}

			var limit = Math.Clamp(Info.RaidLaneOverlapMaxPct, 1, 100);
			if (RaidLaneEnemyStartNear(dest, out var enemyStart))
			{
				var set = RaidLaneSetFor(enemyStart);
				if (set != null)
				{
					foreach (var lane in set.Lanes)
					{
						if (lane.Arc || lane.Edge * 100 < Math.Clamp(Info.RaidLaneSneakEdgeMinPct, 0, 100))
							continue;

						var (start, end) = RaidLanes.Window(lane.Points, leaderCell.X, leaderCell.Y, dest.X, dest.Y);
						if (start < 0 || end - start < 1)
							continue;

						var points = new (int X, int Y)[end - start + 1];
						Array.Copy(lane.Points, start, points, 0, points.Length);
						var d = RaidLanes.Densify(points);
						var bk = RaidLanes.Buckets(d, RaidLaneBucketCells);
						if (RaidLanes.OverlapPct(bk, buckets[0]) >= limit || RaidLanes.OverlapPct(bk, buckets[1]) >= limit)
							continue;

						options.Add(points);
						dense.Add(d);
						buckets.Add(bk);
					}
				}
			}

			var now = World.WorldTick;
			var lengths = new int[options.Count];
			var sums = new long[options.Count];
			for (var k = 0; k < options.Count; k++)
			{
				lengths[k] = RaidLanes.PathLength(options[k]);
				sums[k] = RaidLaneExposureOf(RaidLaneSamples(dense[k]));
			}

			var lenRatio = RaidLanes.LenRatios(lengths);
			var exposure = RaidLanes.NormalizeExposure(sums);
			var features = new List<RaidLanes.Features>(options.Count);
			for (var k = 0; k < options.Count; k++)
			{
				var (own, ally) = RaidLaneRecency(buckets[k], now, journey?.History);
				var edge = RaidLanes.EdgeFraction(dense[k], b.Left, b.Top, b.Right, b.Bottom, Info.RaidLaneEdgeCells);

				// TODO(HARASS-LANES S3): mainOverlap reads 0 until the main army's last route is recorded.
				features.Add(new RaidLanes.Features(lenRatio[k], edge, exposure[k], 0.0, own, ally));
			}

			Func<int, int> draw = journey == null ? n => BotRng.For(Player, nameof(RaidLanes)).Next(n) : journey.Draw;
			var choice = PickSneakLane(features, RaidLanePriors(), draw, out var probabilities);
			if (choice < 0)
				return null;

			RaidLaneRecordUse(buckets[choice], now, journey?.History);
			if (journey == null)
				RaidLaneRow("TankSneak", 0, enemyStart, options.Count, choice, choice, features[choice], probabilities);

			var chosen = options[choice];
			var result = new List<TankSneak.Pt>(chosen.Length);
			foreach (var p in chosen)
				result.Add(new TankSneak.Pt(p.X, p.Y));

			return result;
		}

		static (int X, int Y)[] RaidLaneSneakPoints(List<TankSneak.Pt> arc)
		{
			var points = new (int X, int Y)[arc.Count];
			for (var i = 0; i < points.Length; i++)
				points[i] = (arc[i].X, arc[i].Y);

			return points;
		}

		/// <summary>DEV only: one row per start pair when this seat first holds its lane set (K, each lane's length/edge permille/overlap percent/kind, build time).</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void RaidLaneSetRow(CPos enemyStart, RaidLaneSet set)
		{
			var line = PressureLine("raid_lane_set", "built", enemyStart.X + "," + enemyStart.Y, true);
			if (line == null)
				return;

			var lanes = new StringBuilder();
			for (var i = 0; i < set.Lanes.Count; i++)
			{
				var lane = set.Lanes[i];
				if (i > 0)
					lanes.Append(';');

				lanes.Append(lane.Length).Append('/').Append(RaidLanes.Milli(lane.Edge)).Append('/').Append(lane.OverlapPct).Append('/').Append(lane.Arc ? "arc" : "route");
			}

			CommitPressure(line.Int("home_x", Player.HomeLocation.X).Int("home_y", Player.HomeLocation.Y).Int("enemy_x", enemyStart.X).Int("enemy_y", enemyStart.Y)
				.Int("k", set.Lanes.Count).Str("lanes", lanes.ToString()).Long("build_ms", set.BuildMs).Str("locomotor", raidLaneBook?.Locomotor?.Info.Name ?? "none"));
		}

		/// <summary>DEV only: one row per lane pick (source, K, the chosen index and lane, the chosen lane's features in thousandths, every p_i in permille, the stream).</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void RaidLaneRow(string source, uint leaderId, CPos enemyStart, int k, int chosen, int lane, RaidLanes.Features f, double[] probabilities)
		{
			var line = PressureLine("raid_lane", source, null, true);
			if (line == null)
				return;

			CommitPressure(line.Str("source", source).Long("leader", leaderId).Int("enemy_x", enemyStart.X).Int("enemy_y", enemyStart.Y)
				.Int("k", k).Int("chosen", chosen).Int("lane", lane)
				.Int("len_milli", RaidLanes.Milli(f.Len)).Int("edge_milli", RaidLanes.Milli(f.Edge)).Int("exposure_milli", RaidLanes.Milli(f.Exposure))
				.Int("main_milli", RaidLanes.Milli(f.Main)).Int("recency_milli", RaidLanes.Milli(f.Recency)).Int("ally_milli", RaidLanes.Milli(f.Ally))
				.Str("p_permille", RaidLanes.CompactProbabilities(probabilities)).Str("stream", nameof(RaidLanes)));
		}
	}
}
