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
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CRAWL-PATH5-01, slice P2 (row crawl_path5_01): the world half, for one bot. Two jobs:
	// 1. The plan (CrawlPath5Step): looked at when it changed or every 25 ticks, drawn in bounded steps on ticks without another placement search.
	// 2. A finished building (TryCrawlPath5): its own spot, else a spot it can trade for, else one new first cell, so that it stands on this visit whenever it can.
	//    Without one, today's search runs; the plan's ground opens to it when that search ends without a cell or the building is late (CrawlAskCA).
	// The ground of a building that is not finished is judged by what this bot sees: a passing unit does not end a spot and a hidden building is not known.
	partial class BaseBuilderQueueManagerCA
	{
		readonly Dictionary<string, (CrawlPieceCA Piece, int Tick)> crawlPieces = new();
		readonly ConditionalWeakTable<ProductionItem, CrawlPathPass> crawlFirsts = new();
		readonly HashSet<string> crawlSkipped = new();
		readonly List<CrawlPieceCA> crawlOpen = new();

		CrawlPathPass crawlDrawing;
		CrawlPieceCA[] crawlDrawn;
		int crawlDrawnRevision;
		int crawlSeenRevision = -1;
		int crawlLookAt;
		int crawlMark;
		int crawlWork;
		bool crawlShort;

		/// <summary>The building as the plan sees it. Null = no building. Asked for every legal cell of a search, so it is kept for the tick.</summary>
		internal CrawlPieceCA? CrawlPieceOf(ActorInfo actor)
		{
			if (crawlPieces.TryGetValue(actor.Name, out var known) && known.Tick == world.WorldTick)
				return known.Piece;

			if (actor.TraitInfoOrDefault<BuildingInfo>() is not BuildingInfo bi)
				return null;

			var piece = known.Piece;
			if (piece.Tiles == null)
			{
				var tiles = CrawlSpreadTiles(bi);
				piece = new CrawlPieceCA(actor.Name, 0, CrawlKindCA.Other, tiles,
					actor.TraitInfos<ExitInfo>().Select(e => e.ExitCell).Where(c => !tiles.Contains(c)).Distinct().ToArray(), bi.Dimensions,
					actor.TraitInfoOrDefault<RequiresBuildableAreaInfo>()?.Adjacent ?? 0,
					actor.TraitInfos<GivesBuildableAreaInfo>().Any(g => !g.OnlyAllowPlacementFromSelf));
			}

			var refinery = IsRefineryItem(actor.Name);
			piece = piece with
			{
				Kind = refinery ? CrawlKindCA.Refinery : CrawlSpreadApplies(actor, false, baseBuilder.IsRepairDepot(actor)) ? CrawlKindCA.Real : CrawlKindCA.Other
			};

			crawlPieces[actor.Name] = (piece, world.WorldTick);
			return piece;
		}

		// No remembered enemy threat on the footprint.
		bool CrawlPath5Quiet(in CrawlPieceCA piece, CPos cell)
		{
			p1ThreatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			foreach (var tile in piece.Tiles)
				if (p1ThreatProviders.MergedThreatAt(cell + tile) > 0)
					return false;

			return true;
		}

		// The full test of a finished building, for the queue that built it.
		bool CrawlPath5Legal(CPos cell, ActorInfo actor, BuildingInfo bi, in CrawlPieceCA piece, Actor producer) =>
			EngineLegal(cell, actor, bi, producer) && !baseBuilder.PlacementMaskedOffPath(actor.Name, cell) && !baseBuilder.FragileRearRefinerySpace(actor, cell)
			&& SpaceGapOk(actor, bi, cell) && CrawlPath5Quiet(piece, cell);

		// The ground of a planned building: terrain, and the buildings and other fixed things this bot sees on it or beside it.
		bool CrawlPath5Ground(CPos cell, in CrawlPieceCA piece)
		{
			var actor = world.Map.Rules.Actors[piece.Name];
			var bi = actor.TraitInfo<BuildingInfo>();
			foreach (var tile in piece.Tiles)
			{
				var at = cell + tile;
				if (!world.Map.Contains(at) || world.Map.Ramp[at] != 0)
					return false;

				var terrain = bi.TerrainTypes.Contains(world.Map.GetTerrainInfo(at).Type);
				if (bi.SecondaryTerrainTypes.Count > 0)
					terrain ^= bi.SecondaryTerrainTypes.Contains(world.Map.GetTerrainInfo(cell).Type);

				if (!terrain)
					return false;
			}

			var ring = PlaceGapOn && !GapExempt(actor) ? PlaceGapCA.MinGapCells : 0;
			for (var y = -ring; y < piece.Dims.Y + ring; y++)
				for (var x = -ring; x < piece.Dims.X + ring; x++)
				{
					var at = cell + new CVec(x, y);
					if (!world.Map.Contains(at) || !world.ActorMap.AnyActorsAt(at))
						continue;

					var inside = Array.IndexOf(piece.Tiles, new CVec(x, y)) >= 0;
					foreach (var a in world.ActorMap.GetActorsAt(at))
						if (!a.IsDead && a.IsInWorld && (a.Owner == player || a.CanBeViewedByPlayer(player))
							&& (IsGapStructure(a.Info) || (inside && !a.Info.HasTraitInfo<MobileInfo>())))
							return false;
				}

			// The refinery site guard is asked by itself: PlacementMaskedOffPath holds it only while a refinery search is open.
			return !baseBuilder.PlacementMaskedOffPath(piece.Name, cell) && !baseBuilder.FragileRearRefinerySpace(actor, cell) && CrawlPath5Quiet(piece, cell);
		}

		static PlaceAnywhereCA.Rect CrawlPath5Rect(Actor building)
		{
			var size = building.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
			return new PlaceAnywhereCA.Rect(building.Location.X, building.Location.Y, size.X, size.Y);
		}

		// Every carrier counts as the bot's own (slice P2): an ally's building is in the list only when the lobby lets this bot build beside it.
		// SelfOnly: Produces = it owns a Building queue. With two such yards the engine's test at the finished building decides, and a new first cell is looked for.
		List<CrawlProviderCA> CrawlPath5Providers()
		{
			var producers = new HashSet<Actor>();
			foreach (var category in baseBuilder.Info.BuildingQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					producers.Add(queue.Actor);

			var providers = new List<CrawlProviderCA>();
			foreach (var a in PlaceAnywhereProviders())
				providers.Add(new CrawlProviderCA(CrawlPath5Rect(a), 0, a.Info.TraitInfos<GivesBuildableAreaInfo>().All(g => g.OnlyAllowPlacementFromSelf), producers.Contains(a)));

			return providers;
		}

		List<PlaceAnywhereCA.Rect> CrawlPath5Own()
		{
			var own = new List<PlaceAnywhereCA.Rect>();
			foreach (var b in playerBuildings)
				if (!b.IsDead && b.IsInWorld && IsGapStructure(b.Info))
					own.Add(CrawlPath5Rect(b));

			return own;
		}

		CrawlPathPass CrawlPath5Pass(IReadOnlyList<CrawlPieceCA> pieces, CPos goal, List<CrawlProviderCA> providers, List<PlaceAnywhereCA.Rect> own)
		{
			var before = int.MaxValue;
			foreach (var rect in own)
				before = (int)Math.Min(before, CrawlSpreadCA.DistanceSq(rect, goal));

			// No refinery site: it is known only for a field already in build reach, and PlacementMaskedOffPath keeps that one free.
			return new CrawlPathPass(pieces, new CrawlGoalCA(goal, before, "path"),
				RefineryLearn.Resolve(CrawlKnobs(), CrawlSpreadCA.ReachKnob, CrawlSpreadCA.ReachPrior, CrawlSpreadCA.ReachMin, CrawlSpreadCA.ReachMax), providers, own, null,
				RefineryLearn.Resolve(CrawlKnobs(), CrawlSpreadCA.ProgressKnob, CrawlSpreadCA.ProgressPrior, CrawlSpreadCA.ProgressMin, CrawlSpreadCA.ProgressMax),
				RefineryLearn.Resolve(CrawlKnobs(), CrawlSpreadCA.GapKnob, CrawlSpreadCA.GapPrior, CrawlSpreadCA.GapMin, CrawlSpreadCA.GapMax),
				PlaceGapOn ? PlaceGapCA.MinGapCells : 0, static (_, _) => true, world.Map.Contains);
		}

		CPos? CrawlPath5Goal() => CurrentCrawl() is { } frame ? CrawlSpreadGoals(frame)[0].Cell : null;

		// True = this visit is taken: the building was placed, or its new first cell is still being looked for. False = today's searches run.
		bool TryCrawlPath5(IBot bot, ProductionQueue queue, ProductionItem item, ActorInfo actor, string orderString, out bool active)
		{
			active = false;
			if (!item.Done || orderString != "PlaceBuilding" || !baseBuilder.CrawlPath5On
				|| actor.TraitInfoOrDefault<BuildingInfo>() is not BuildingInfo bi || CrawlPieceOf(actor) is not { Kind: CrawlKindCA.Real } piece)
				return false;

			var plan = baseBuilder.CrawlPlan;
			var ask = baseBuilder.CrawlAskOf(item);
			if (ask.Missed)
				return false;

			bool Legal(CPos cell) => !plan.OnOrder(piece, cell) && CrawlPath5Legal(cell, actor, bi, piece, queue.Actor);
			bool Usable(int i) => Legal(plan.Spots[i].Cell) && (plan.Spots[i].Lost || !LostHere(plan.Spots[i].Cell));

			var own = plan.IndexOf(piece);
			if (own >= 0)
			{
				if (Usable(own))
					return PlaceOnCrawlPath(bot, queue, item, actor, orderString, plan.Spots[own].Cell, "own_spot", own, out active);

				if (CrawlSpotsCA.Trade(plan.Spots, own, CrawlPath5Providers(), static (_, _) => true, Usable) is { } traded)
				{
					plan.Swap(traded);
					own = plan.IndexOf(piece);
					return PlaceOnCrawlPath(bot, queue, item, actor, orderString, plan.Spots[own].Cell, "traded", own, out active);
				}
			}
			else
				for (var i = 0; i < plan.Spots.Count; i++)
					if (plan.Spots[i].Piece.Kind == CrawlKindCA.Filler && CrawlSpotsCA.Fits(piece, plan.Spots[i].Cell, plan.Spots[i]) && Usable(i))
					{
						plan.Fill(i, piece);
						return PlaceOnCrawlPath(bot, queue, item, actor, orderString, plan.Spots[i].Cell, "filler_spot", i, out active);
					}

			if (ask.Remade || (plan.Goal ?? CrawlPath5Goal()) is not CPos goal)
				return false;

			if (DeferPlaceAnywhereStep(queue))
			{
				KeepPendingAnywhere(queue, item, BuildingType.Building);
				return true;
			}

			// One new first cell for this building, whatever the plan held there. The rest is drawn in the normal steps.
			if (!crawlFirsts.TryGetValue(item, out var first))
				crawlFirsts.Add(item, first = CrawlPath5Pass([piece], goal, CrawlPath5Providers(), CrawlPath5Own()));

			NotePlaceAnywhereStep();
			if (first.Step(CrawlGrant(), (_, cell) => Legal(cell), LostHere) && world.WorldTick - baseBuilder.CrawlReadyAt(item) < CrawlPlanCA.LateTicks)
			{
				KeepPendingAnywhere(queue, item, BuildingType.Building);
				return true;
			}

			ask.Remade = true;
			crawlFirsts.Remove(item);
			if (first.Path.Count == 0)
			{
				CrawlPath5Row("no_first_cell", item.Item, null, own);
				return false;
			}

			// Its old spot is not where it goes: that spot and the ones behind it are planned again.
			if (own >= 0)
				plan.Cut(own);

			plan.Take(first.Path[0]);
			return PlaceOnCrawlPath(bot, queue, item, actor, orderString, first.Path[0].Cell, "new_first", first.Window, out active);
		}

		bool PlaceOnCrawlPath(IBot bot, ProductionQueue queue, ProductionItem item, ActorInfo actor, string orderString, CPos cell, string why, int spot, out bool active)
		{
			DropPendingAnywhere(queue);
			PlaceAnywhereReset();
			defenseMaskActive = false;
			lastFrontBackPick = null;
			demandAdvisedDefense = false;
			CrawlPath5Row(why, item.Item, cell, spot);

			// The same guard as the nearest-cell pass: the crawl ranking must not move the building again.
			crawlHoldPlacing = true;
			try
			{
				active = FinishReadyPlacement(bot, queue, item, actor, null, BuildingType.Building, cell, 0, orderString, false, false, 0, false, rankedHold: true);
			}
			finally
			{
				crawlHoldPlacing = false;
			}

			// No order went out: a rule after the plan refused this spot. From now on today's searches decide, with their own exits, so the building never waits for one spot.
			if (!baseBuilder.CrawlPlan.InOrder(item))
			{
				baseBuilder.CrawlAskOf(item).Missed = true;
				CrawlPath5Row("no_order", item.Item, cell, spot);
			}

			return true;
		}

		// What this bot builds next: finished, in production (soonest first), the planner's link, then the buildings it does not own yet.
		List<CrawlWantCA> CrawlPath5Wants(CrawlPlanCA plan)
		{
			var started = new List<ProductionItem>();
			foreach (var category in baseBuilder.Info.BuildingQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					foreach (var item in queue.AllQueued())
						if ((item.Started || item.Done) && !plan.InOrder(item))
							started.Add(item);

			var wants = new List<CrawlWantCA>();
			var names = new HashSet<string>();
			void Add(string name, bool inProduction)
			{
				if (name != null && !crawlSkipped.Contains(name) && world.Map.Rules.Actors.TryGetValue(name, out var actor)
					&& CrawlPieceOf(actor) is { Kind: CrawlKindCA.Real } piece)
				{
					names.Add(name);
					wants.Add(new CrawlWantCA(piece, inProduction));
				}
			}

			foreach (var item in started.OrderBy(i => i.Done ? 0 : 1).ThenBy(i => i.RemainingTime).ThenBy(i => i.Item, StringComparer.Ordinal))
				Add(item.Item, true);

			var link = baseBuilder.RefineryLawProvider()?.WantedLinkBuilding;
			if (link != null && !names.Contains(link))
				Add(link, false);

			if (baseBuilder.CrawlPath5Core.Count > 0)
			{
				var standing = new HashSet<string>();
				foreach (var b in playerBuildings)
					standing.Add(b.Info.Name);

				foreach (var name in baseBuilder.CrawlPath5Core)
					if (!names.Contains(name) && !standing.Contains(name))
						Add(name, false);
			}

			return wants;
		}

		// Ground for a building nobody knows yet: the footprint of a power plant this bot can build. It orders nothing.
		CrawlPieceCA? CrawlPath5Filler()
		{
			ActorInfo plant = null;
			foreach (var category in baseBuilder.Info.BuildingQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					foreach (var actor in queue.BuildableItems())
						if (baseBuilder.Info.PowerTypes.Contains(actor.Name) && (plant == null || string.CompareOrdinal(actor.Name, plant.Name) < 0)
							&& CrawlPieceOf(actor) is { Kind: CrawlKindCA.Real })
							plant = actor;

			return plant == null ? null : CrawlPieceOf(plant).Value with { Kind = CrawlKindCA.Filler };
		}

		bool CrawlPath5Stands(CrawlPlannedCA spot)
		{
			foreach (var b in playerBuildings)
				if (b.Location == spot.Cell && !b.IsDead && b.IsInWorld)
					return true;

			return false;
		}

		/// <summary>A placement search of this manager ran this tick.</summary>
		internal bool SearchedThisTick => paStepTick == world.WorldTick || classicScanTick == world.WorldTick;

		/// <summary>One bounded step of the plan. Called once per module visit, after the queue managers, in a tick without another placement search of this bot.</summary>
		internal void CrawlPath5Step()
		{
			var plan = baseBuilder.CrawlPlan;
			var now = world.WorldTick;
#if CAMEO_DEV_LOGGING
			var start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			if (crawlDrawing != null && crawlDrawnRevision != plan.Revision)
				crawlDrawing = null;

			if (crawlDrawing != null)
				CrawlPath5Draw(plan);
			else if (now >= crawlLookAt || crawlSeenRevision != plan.Revision)
			{
				crawlLookAt = now + CrawlPlanCA.LookTicks;
				playerBuildings = baseBuilder.PaceOn ? baseBuilder.PaceBuildings() :
					world.ActorsHavingTrait<Building>().Where(a => a.Owner == player).ToArray();
				CrawlPath5Look(plan, now);
				crawlSeenRevision = plan.Revision;
			}
			else
				return;

#if CAMEO_DEV_LOGGING
			CrawlPath5Cost((int)System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds);
#endif
		}

		void CrawlPath5Look(CrawlPlanCA plan, int now)
		{
			if (CrawlPath5Goal() is not CPos goal)
			{
				plan.Begin(null, now);
				return;
			}

			plan.Settle(CrawlPath5Stands, now);
			if (plan.Goal is not CPos last || !CrawlPlanCA.SameGoal(last, goal))
			{
				plan.Begin(goal, now);
				crawlMark = -1;
			}

			goal = plan.Goal.Value;

			// The mark changes when a building was placed or lost or a production started: only then is a building that found no cell tried again.
			var inProduction = 0;
			var work = 0;
			foreach (var category in baseBuilder.Info.BuildingQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
					if (queue.CurrentItem() is { Started: true } head)
					{
						inProduction = unchecked(inProduction * 31 + (int)BotRng.Fnv1a(head.Item));
						if (!head.Done && world.Map.Rules.Actors.TryGetValue(head.Item, out var built) && CrawlPieceOf(built) is { Kind: CrawlKindCA.Real })
							work = unchecked((work * 31 + (int)BotRng.Fnv1a(head.Item)) * 31 + head.RemainingTime);
					}

			var mark = unchecked(playerBuildings.Length * 65537 + inProduction) & int.MaxValue;
			if (mark != crawlMark)
			{
				crawlMark = mark;
				crawlSkipped.Clear();
				crawlShort = false;
			}

			var wants = CrawlPath5Wants(plan);

			// A production that stands still (no money, on hold) is no progress: only remaining time that moved since the last look counts.
			var busy = plan.Orders > 0 || (work != 0 && work != crawlWork);
			crawlWork = work;

			if (plan.Resting(now, RefineryLearn.Resolve(CrawlKnobs(), CrawlPlanCA.StallKnob, CrawlPlanCA.StallPrior, CrawlPlanCA.StallMin, CrawlPlanCA.StallMax), busy, mark, out var ended))
			{
				if (ended)
					CrawlPath5Row("no_progress", null, goal, -1);

				return;
			}

			var providers = CrawlPath5Providers();
			var own = CrawlPath5Own();
			for (var i = 0; i < plan.Orders; i++)
			{
				own.Add(plan.Ordered(i).Rect);
				if (plan.Ordered(i).Piece.GivesArea)
					providers.Add(new CrawlProviderCA(plan.Ordered(i).Rect, 0, false, false));
			}

			var had = plan.Spots.Count;
			var kept = CrawlPlanCA.Kept(plan.Spots, wants, i => CrawlPath5Ground(plan.Spots[i].Cell, plan.Spots[i].Piece)
				&& (plan.Spots[i].Lost || !LostHere(plan.Spots[i].Cell)) && CrawlSpotsCA.Carried(plan.Spots, i, providers, static (_, _) => true), crawlOpen);

			var pieces = RefineryLearn.Resolve(CrawlKnobs(), CrawlPlanCA.PiecesKnob, CrawlPlanCA.PiecesPrior, CrawlPlanCA.PiecesMin, CrawlPlanCA.PiecesMax);
			kept = Math.Min(kept, pieces);
			if (kept < had)
			{
				plan.Cut(kept);
				crawlShort = false;
			}

			if (crawlShort || kept >= pieces)
				return;

			if (crawlOpen.Count > pieces - kept)
				crawlOpen.RemoveRange(pieces - kept, crawlOpen.Count - (pieces - kept));

			if (crawlOpen.Count < pieces - kept && CrawlPath5Filler() is CrawlPieceCA filler)
				while (crawlOpen.Count < pieces - kept)
					crawlOpen.Add(filler);

			if (crawlOpen.Count == 0)
				return;

			foreach (var spot in plan.Spots)
			{
				own.Add(spot.Rect);
				if (spot.Piece.GivesArea)
					providers.Add(new CrawlProviderCA(spot.Rect, 0, false, false));
			}

			crawlDrawn = crawlOpen.ToArray();
			crawlDrawing = CrawlPath5Pass(crawlDrawn, goal, providers, own);
			crawlDrawnRevision = plan.Revision;
		}

		void CrawlPath5Draw(CrawlPlanCA plan)
		{
			var gap = PlaceGapOn ? PlaceGapCA.MinGapCells : 0;
			bool Legal(int index, CPos cell)
			{
				var piece = crawlDrawn[index];
				var rect = new PlaceAnywhereCA.Rect(cell.X, cell.Y, piece.Dims.X, piece.Dims.Y);
				foreach (var spot in plan.Spots)
					if (CrawlPathPass.Overlaps(rect, spot.Rect) || CrawlSpreadCA.Gap(rect, spot.Rect) < gap
						|| CrawlSpotsCA.AnyIn(spot.Piece.Exits, spot.Cell, rect) || CrawlSpotsCA.AnyIn(piece.Exits, cell, spot.Rect))
						return false;

				for (var i = 0; i < plan.Orders; i++)
					if (CrawlPathPass.Overlaps(rect, plan.Ordered(i).Rect) || CrawlSpreadCA.Gap(rect, plan.Ordered(i).Rect) < gap)
						return false;

				return CrawlPath5Ground(cell, piece);
			}

			NotePlaceAnywhereStep();
			if (crawlDrawing.Step(CrawlGrant(), Legal, LostHere))
				return;

			var drawn = crawlDrawing;
			crawlDrawing = null;
			crawlShort = drawn.Path.Count < crawlDrawn.Length;
			foreach (var i in drawn.Skipped)
				if (crawlDrawn[i].Kind == CrawlKindCA.Real)
				{
					crawlSkipped.Add(crawlDrawn[i].Name);
					CrawlPath5Row(drawn.WasCarried(i) ? "skipped_no_cell" : "skipped_not_carried", crawlDrawn[i].Name, null, i);
				}

			plan.Extend(drawn.Path);
			CrawlPath5Row(plan.Spots.Count == 0 ? "plan_empty" : "drawn", null, plan.Goal, drawn.Window);
			CrawlPath5SpotRows(plan);
		}

		// Decision-log rows (topic crawl_path5). spot = the place in the plan; for "drawn" and "new_first" the group of standing buildings it hangs on.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void CrawlPath5Row(string reason, string item, CPos? cell, int spot)
		{
#if CAMEO_DEV_LOGGING
			if (world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions is not { Enabled: true } sink)
				return;

			var plan = baseBuilder.CrawlPlan;
			var line = BotDecisionLine.Begin("decision", world.WorldTick, "base_builder").Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", "crawl_path5").Str("reason", reason).Str("item", item ?? string.Empty).Int("spot", spot).Int("spots", plan.Spots.Count).Int("orders", plan.Orders);
			if (cell is CPos at)
				line.Int("x", at.X).Int("y", at.Y);

			// Which planned building was in the way.
			if (reason == "refused" && spot >= 0 && spot < plan.Spots.Count)
				line.Str("planned", plan.Spots[spot].Piece.Name).Int("planned_x", plan.Spots[spot].Cell.X).Int("planned_y", plan.Spots[spot].Cell.Y);

			sink.Commit(line);
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CrawlPath5SpotRows(CrawlPlanCA plan)
		{
#if CAMEO_DEV_LOGGING
			for (var i = 0; i < plan.Spots.Count; i++)
				CrawlPath5Row(plan.Spots[i].Piece.Kind == CrawlKindCA.Filler ? "spot_filler" : "spot", plan.Spots[i].Piece.Name, plan.Spots[i].Cell, i);
#endif
		}

#if CAMEO_DEV_LOGGING
		int crawlPath5Worst;

		// The slowest step so far, one row for each new worst one.
		void CrawlPath5Cost(int us)
		{
			if (world.WorldTick <= 10 || us <= crawlPath5Worst)
				return;

			crawlPath5Worst = us;
			CrawlPath5Row("step_us", null, null, us);
		}
#endif
	}
}
