#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-LEARN-01 L2 FIELD ROUTE (plan CRAWL_LEARN_01_PLAN_03, triage #4, USER ruling 12-09: "maybe they tried to crawl over a cliff, which is not possible. They need to crawl around the cliff.").
	// The aim of the crawl link was the field's nearest resource cell, a straight line: a cliff band wider than a link step left the placement search with no forward cell, so the field was parked. With the row on the aim is the
	// next waypoint of a PATH OF BUILDABLE CELLS from the own frontier to the goal field (CrawlRouteSearch, a bounded resumable A*), so the chain goes around terrain the link cannot stand on. A goal with no such path is parked
	// with its reason logged (no_buildable_path), never aimed at straight; while the bounded search is still running no link is wanted (route_searching). Needs crawl_goal_commit (one stable goal to route to).
	//
	// Work per plan (PERF RULE: no call of 5 ms or more after tick 10): ONE bounded search slice (at most 24000 neighbour lookups and 600 terrain tests, see CrawlRoute), plus on a start or a restart the selection of the 64
	// own cells nearest the goal (one pass with a bounded heap) and a sample of at most 48 cells of the goal field, plus the waypoint rule (a backward scan that stops at the first attached path cell; its set probes are
	// counted in what is left of the same 24000 lookups after the search slice, and a long route on a large base is read over a few plans). A restart or a refinement never runs a second slice in the same plan.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlRoute;
		bool CrawlRouteOn => Info.CrawlRoute && CrawlGoalCommitOn && !ablateCrawlRoute.Off(player, AblationIds.CrawlRoute);

		enum CrawlRouteResult
		{
			/// <summary>No route aim: the straight edge of the field stands (the field is in reach of the built route).</summary>
			Straight,

			/// <summary>The aim is the next waypoint of the route.</summary>
			Aim,

			/// <summary>The bounded search is not finished (or was just restarted): no link is wanted at this plan.</summary>
			Searching,

			/// <summary>Every buildable cell reachable from the frontier was explored on both lattices: the goal cannot be crawled to from here.</summary>
			NoPath,

			/// <summary>The link has no footprint or the bot owns no building to link from: there is no frontier to route from, so no link is wanted (the straight edge is never used for it).</summary>
			NoFrontier,
		}

		CrawlRouteSearch crawlRouteSearch;
		int crawlRouteGoal = -1;
		int crawlRouteStride = CrawlRoute.Stride;
		BuildingInfo crawlRouteBuilding;

		// The waypoint scan of this plan's path (resumable over plans, see CrawlRouteAimScan) and the aim of the last finished scan, kept while a scan is still running. Both reset with the search.
		CrawlRouteAimScan crawlRouteAimScan;
		CPos? crawlRouteLastAim;
		string crawlRouteLogKey;

		const int CrawlPlannedFootprintCount = 5;
		readonly HashSet<CPos> crawlPlannedFootprintCells = new();
		readonly List<CVec> crawlPlannedFootprintOffsets = new();
		BuildingInfo crawlPlannedFootprintBuilding;
		int crawlPlannedFootprintStart = -1;
		int crawlPlanRevision;

		IReadOnlySet<CPos> IBotExpansionTargetProvider.CrawlPlannedFootprintCells =>
			LawActive && CrawlRouteOn && crawlRouteLastAim.HasValue && crawlTargetEdge == crawlRouteLastAim
				&& Target?.Index == crawlRouteGoal && crawlPlannedFootprintCells.Count != 0 ? crawlPlannedFootprintCells : null;

		int IBotExpansionTargetProvider.CrawlPlanRevision =>
			((IBotExpansionTargetProvider)this).CrawlPlannedFootprintCells != null ? crawlPlanRevision : 0;

		void ResetCrawlPlannedFootprints()
		{
			if (crawlPlannedFootprintCells.Count != 0)
				crawlPlanRevision++;

			crawlPlannedFootprintCells.Clear();
			crawlPlannedFootprintStart = -1;
		}

		void UpdateCrawlPlannedFootprints(int attachedIndex, CPos aim, BuildingInfo building)
		{
			var path = crawlRouteSearch.Path;
			// AimScan either keeps an unbuilt attached waypoint or advances one from a built waypoint.
			var start = path[attachedIndex] == aim ? attachedIndex : attachedIndex + 1;
			if (start == crawlPlannedFootprintStart)
				return;

			ResetCrawlPlannedFootprints();
			crawlPlannedFootprintStart = start;
			if (!ReferenceEquals(crawlPlannedFootprintBuilding, building))
			{
				crawlPlannedFootprintBuilding = building;
				crawlPlannedFootprintOffsets.Clear();
				foreach (var tile in building.Tiles(CPos.Zero))
					crawlPlannedFootprintOffsets.Add(new CVec(tile.X, tile.Y));

				crawlPlannedFootprintCells.EnsureCapacity(CrawlPlannedFootprintCount * crawlPlannedFootprintOffsets.Count);
			}

			var end = Math.Min(path.Count, start + CrawlPlannedFootprintCount);
			for (var i = start; i < end; i++)
				foreach (var offset in crawlPlannedFootprintOffsets)
					crawlPlannedFootprintCells.Add(path[i] + offset);

			crawlPlanRevision++;
		}

		// The terrain half of the engine's placement rule (the same test as the base builder's StaticallyPlaceable): every footprint tile inside the map, not on a ramp, a terrain type the building accepts, with the secondary-type
		// exclusion read at the top-left cell. A cliff, a river or the map edge fails it; what stands on a cell now never does (trees and units move, terrain does not).
		bool CrawlRouteCellBuildable(CPos cell, BuildingInfo bi)
		{
			foreach (var t in bi.Tiles(cell))
			{
				if (!world.Map.Contains(t) || world.Map.Ramp[t] != 0)
					return false;

				var accepted = bi.TerrainTypes.Contains(world.Map.GetTerrainInfo(t).Type);
				if (bi.SecondaryTerrainTypes.Count != 0)
					accepted ^= bi.SecondaryTerrainTypes.Contains(world.Map.GetTerrainInfo(cell).Type);

				if (!accepted)
					return false;
			}

			return true;
		}

		void StartCrawlRoute(FieldScore goal, IReadOnlyList<CPos> buildingTiles, BuildingInfo bi)
		{
#if CAMEO_DEV_LOGGING
			var startBegin = System.Diagnostics.Stopwatch.GetTimestamp();
#endif

			// The 64 own cells nearest the goal: one pass over the own cells with a bounded heap, never a sort of all of them.
			var starts = CrawlRoute.NearestCells(buildingTiles, goal.Center, CrawlRoute.MaxStartCells);

			// The field whose centre is the goal's: a linear scan, no sort.
			RefineryField field = null;
			var fieldDistance = int.MaxValue;
			if (fields != null)
				foreach (var f in fields)
				{
					var d = (f.Center - goal.Center).LengthSquared;
					if (d < fieldDistance)
					{
						fieldDistance = d;
						field = f;
					}
				}

			// The goal region is every cell within the reach of a resource cell of the goal field; the field's own extent widens the cheap pre-test around its centre. The per-node test reads an even sample of at most
			// MaxGoalCells cells of the field (every sampled cell is a real resource cell, so the region is never over-claimed), and only nodes inside the pre-test radius run it.
			var extent = 0;
			Func<CPos, bool> inGoal = null;
			var reach = Math.Max(1, Info.ReachCells);
			if (field?.Cells != null && field.Cells.Count > 0)
			{
				foreach (var c in field.Cells)
					extent = Math.Max(extent, (c - goal.Center).Length);

				var sample = CrawlRoute.Thin(field.Cells, CrawlRoute.MaxGoalCells);
				var reachSq = (long)reach * reach;
				inGoal = cell =>
				{
					foreach (var c in sample)
						if ((long)(c - cell).LengthSquared <= reachSq)
							return true;

					return false;
				};
			}

			crawlRouteSearch = new CrawlRouteSearch(crawlRouteStride, Info.LinkStepCells, Info.ReachCells, goal.Center, reach + extent, starts,
				cell => CrawlRouteCellBuildable(cell, bi), inGoal);
			crawlRouteGoal = goal.Index;
			crawlRouteBuilding = bi;
			crawlRouteAimScan = null;
			crawlRouteLastAim = null;
			ResetCrawlPlannedFootprints();
			crawlRouteBestAttached = -1; // CRAWL-LINK-01 F5: a new path is a new baseline (its first aim is not progress)
#if CAMEO_DEV_LOGGING
			LogCrawlRouteWork("start", goal.Index, startBegin);
#endif
		}

		// One bounded slice of the search: at most the node budget of the lattice, the terrain-test budget and the lookup budget. The DEV build times the call (a call of 5 ms or more is the PERF RULE gate after tick 10;
		// the maximum only counts ticks after 10) and writes one CRAWL-ROUTE-01 debug line per call; a release build has no timer and no line.
		CrawlRouteVerdict StepCrawlRoute(int goalIndex)
		{
#if CAMEO_DEV_LOGGING
			var begin = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var verdict = crawlRouteSearch.Step(CrawlRoute.Budget(crawlRouteStride), CrawlRoute.TerrainTestsPerCall, CrawlRoute.LookupsPerCall);
			CrawlPlanSpent(crawlRouteSearch.LastCallLookups, crawlRouteSearch.LastCallTests);
#if CAMEO_DEV_LOGGING
			var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - begin) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			if (world.WorldTick > 10)
				crawlRouteMaxCallMs = Math.Max(crawlRouteMaxCallMs, ms);

			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"CRAWL-ROUTE-01 player={player.ClientIndex} tick={world.WorldTick} field={goalIndex} stride={crawlRouteStride} verdict={verdict} " +
					$"ms={ms.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} max_ms={crawlRouteMaxCallMs.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} " +
					$"expansions={crawlRouteSearch.LastCallExpansions} tests={crawlRouteSearch.LastCallTests} lookups={crawlRouteSearch.LastCallLookups} " +
					$"total_expansions={crawlRouteSearch.Expansions} total_tests={crawlRouteSearch.TerrainTests} over_5ms={(ms >= 5.0 && world.WorldTick > 10)}");
#endif
			return verdict;
		}

#if CAMEO_DEV_LOGGING
		double crawlRouteMaxCallMs;

		// The work around the search slice that is not a slice (the start of a search with its goal-region sample, the waypoint rule): one CRAWL-ROUTE-01 line each, with the same tick-after-10 rule for the maximum, so the
		// cost of the goal test and of the waypoint rule is read from the log and not guessed (Orchestrator, L2 ee7c670b4 review note).
		void LogCrawlRouteWork(string work, int goalIndex, long begin, int lookups = 0)
		{
			var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - begin) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			if (world.WorldTick > 10)
				crawlRouteMaxCallMs = Math.Max(crawlRouteMaxCallMs, ms);

			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"CRAWL-ROUTE-01 player={player.ClientIndex} tick={world.WorldTick} field={goalIndex} work={work} lookups={lookups} " +
					$"ms={ms.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} max_ms={crawlRouteMaxCallMs.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} " +
					$"over_5ms={(ms >= 5.0 && world.WorldTick > 10)}");
		}
#endif

		/// <summary>
		/// The route aim of the committed goal for the cells the bot owns now. Runs ONE bounded search slice per plan (state kept between plans), then reads the next waypoint of the path. A frontier that has left the route
		/// restarts the search from the cells it owns now, and a coarse search that finds nothing is followed by one fine search: both start now and take their first slice at the next plan.
		/// </summary>
		CrawlRouteResult CrawlRouteAim(FieldScore goal, IReadOnlyList<CPos> buildingTiles, ActorInfo linkInfo, out CPos aim)
		{
			aim = default;
			var bi = linkInfo?.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null || buildingTiles == null || buildingTiles.Count == 0)
			{
				RecordCrawlRoute("no_frontier", goal.Index, null);
				return CrawlRouteResult.NoFrontier;
			}

			if (crawlRouteSearch == null || crawlRouteGoal != goal.Index || !ReferenceEquals(crawlRouteBuilding, bi))
			{
				crawlRouteStride = CrawlRoute.Stride;
				StartCrawlRoute(goal, buildingTiles, bi);
			}

			var verdict = StepCrawlRoute(goal.Index);
			if (verdict == CrawlRouteVerdict.Searching)
			{
				RecordCrawlRoute("searching", goal.Index, null);
				return CrawlRouteResult.Searching;
			}

			if (verdict == CrawlRouteVerdict.Unreachable)
			{
				// The coarse lattice can miss a hop a link could take: one fine search (every cell a node) before the goal is called unreachable.
				if (crawlRouteStride > CrawlRoute.FineStride)
				{
					crawlRouteStride = CrawlRoute.FineStride;
					StartCrawlRoute(goal, buildingTiles, bi);
					RecordCrawlRoute("refine", goal.Index, null);
					return CrawlRouteResult.Searching;
				}

				RecordCrawlRoute("no_path", goal.Index, null);
				return CrawlRouteResult.NoPath;
			}

#if CAMEO_DEV_LOGGING
			var aimBegin = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			// The waypoint rule is a backward scan whose probes are counted in what is left of this plan's lookup budget after the search slice (a Found search takes none): a long route on a large base is read over a few plans,
			// and in the meantime the aim of the last finished scan stands, or no link is wanted when there is none yet. Never a straight aim, never a spike (Orchestrator ruling on f03401039).
			crawlRouteAimScan ??= new CrawlRouteAimScan(crawlRouteSearch.Path, buildingTiles, Info.ReachCells, CrawlRoute.CoverCells(crawlRouteStride, Info.LinkStepCells, Info.ReachCells));
			var finished = crawlRouteAimScan.Step(Math.Max(0, CrawlRoute.LookupsPerCall - crawlRouteSearch.LastCallLookups), out var kind, out aim);
			CrawlPlanSpent(crawlRouteAimScan.LastCallLookups);
#if CAMEO_DEV_LOGGING
			LogCrawlRouteWork("aim", goal.Index, aimBegin, crawlRouteAimScan.LastCallLookups);
#endif
			if (!finished)
			{
				if (crawlRouteLastAim is CPos previous)
				{
					aim = previous;
					RecordCrawlRoute("aim_scanning", goal.Index, aim);
					return CrawlRouteResult.Aim;
				}

				aim = default;
				RecordCrawlRoute("aim_scanning", goal.Index, null);
				return CrawlRouteResult.Searching;
			}

			var attachedIndex = crawlRouteAimScan.AttachedIndex;
			crawlRouteAimScan = null;
			crawlRouteLastAim = kind == CrawlRouteAimKind.Aim ? (CPos?)aim : null;
			if (kind == CrawlRouteAimKind.Aim)
			{
				UpdateCrawlPlannedFootprints(attachedIndex, aim, bi);
				NoteCrawlRouteAttached(attachedIndex, false);
				RecordCrawlRoute("aim", goal.Index, aim);
				return CrawlRouteResult.Aim;
			}

			ResetCrawlPlannedFootprints();
			if (kind == CrawlRouteAimKind.GoalReached)
			{
				NoteCrawlRouteAttached(attachedIndex, true);
				RecordCrawlRoute("goal_reached", goal.Index, null);
				return CrawlRouteResult.Straight;
			}

			// Stale: no cell of the path can be reached from the own cells any more (the frontier left the route, or a link was lost). Search again from the cells owned now; the new search takes its first slice at the next plan.
			RecordCrawlRoute("restart", goal.Index, null);
			StartCrawlRoute(goal, buildingTiles, bi);
			return CrawlRouteResult.Searching;
		}

		/// <summary>
		/// The crawl_route step of <c>UpdateCrawlWant</c>, after the straight edge is set. Row off or the field in reach of the built route: false, the plan goes on. A waypoint: it replaces the aim edge, false. No buildable path:
		/// the goal is parked, the route forgotten and the reason logged; a search still running or no frontier to route from: the reason is logged; in all three the aim is cleared and true is returned (the plan ends, no
		/// link is wanted).
		/// </summary>
		bool ApplyCrawlRoute(IReadOnlyList<CPos> buildingTiles, ActorInfo linkInfo)
		{
			if (!CrawlRouteOn || Target is not FieldScore goal)
				return false;

			var result = CrawlRouteAim(goal, buildingTiles, linkInfo, out var aim);
			if (result == CrawlRouteResult.Aim)
			{
				crawlTargetEdge = aim;
				return false;
			}

			if (result == CrawlRouteResult.Straight)
				return false;

			var reason = "route_searching";
			if (result == CrawlRouteResult.NoFrontier)
				reason = "route_no_frontier";

			if (result == CrawlRouteResult.NoPath)
			{
				reason = "no_buildable_path";
				crawlParkedUntil[goal.Index] = world.WorldTick + Info.CrawlNoAdvanceParkTicks;
				NoteCrawlParkWhy(goal.Index, CrawlGoalHold.BlockedNoPath);
				ForgetCrawlRoute();
			}

			RecordCrawlRefusal(reason, goal);
			crawlTargetEdge = null;
			return true;
		}

		// A parked goal starts a fresh search when it is picked again: the frontier will have moved.
		void ForgetCrawlRoute()
		{
			crawlRouteSearch = null;
			crawlRouteGoal = -1;
			crawlRouteStride = CrawlRoute.Stride;
			crawlRouteBuilding = null;
			crawlRouteBestAttached = -1;
			crawlRouteAimScan = null;
			crawlRouteLastAim = null;
			ResetCrawlPlannedFootprints();
		}

		// One row when the route state, the goal or the aim changes (not one per replan). Observation only; the decision log must be enabled.
		void RecordCrawlRoute(string state, int goalIndex, CPos? aim)
		{
			if (!CrawlDecisionLogOn)
				return;

			var key = state + "|" + goalIndex + "|" + (aim.HasValue ? aim.Value.X + "," + aim.Value.Y : "-");
			if (key == crawlRouteLogKey)
				return;

			crawlRouteLogKey = key;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_route")
				.Str("reason", state)
				.Int("field", goalIndex)
				.Int("nodes", crawlRouteSearch?.Path.Count ?? 0)
				.Int("expansions", crawlRouteSearch?.Expansions ?? 0)
				.Int("aim_x", aim?.X ?? -1)
				.Int("aim_y", aim?.Y ?? -1));
		}
	}
}
