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
using System.Diagnostics;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// CRAWL-HOLD-01 (USER: every non-fragile building advances the crawl; Orchestrator 12-22; row crawl_hold_01; game 3 trace): the pure rules.
	/// A blocked crawl search keeps the READY building until the READY watchdog ends the wait, one placement order is in flight per item, and the
	/// wait ends at a ranked cell, then the nearest legal fallback. No world access and no random draw in this class.
	/// </summary>
	public static class CrawlHoldCA
	{
		/// <summary>Ticks after a placement order in which the same item gets no second order, unless the ordered cell is no longer legal.</summary>
		public const int OrderHoldTicks = 40;

		/// <summary>Placement orders the nearest-cell pass gives one item before today's path takes over.</summary>
		public const int MaxNearestOrders = 3;

		/// <summary>Candidate rectangles (one per provider) collected in one visit of the list build.</summary>
		public const int ProvidersPerVisit = 16;

		/// <summary>A rotating (temporarily blocked) search skipped the yield hold. With the row on it holds too, but only while the watchdog can end the wait.</summary>
		public static bool RotateHolds(bool rotate, bool on, bool watchdogOn) => !rotate || (on && watchdogOn);

		public static bool OrderInFlight(int now, int orderedAt, bool cellStillLegal) =>
			orderedAt >= 0 && cellStillLegal && now - orderedAt < OrderHoldTicks;

		/// <summary>Crawl-ranked buildings and war factories that extend the buildable area. Refineries, defences and plugs keep their own site rules.</summary>
		public static bool Applies(bool crawlRanked, bool warFactory, bool refinery, bool givesArea, bool needsArea, bool attacks, bool plug) =>
			(crawlRanked || warFactory) && !refinery && givesArea && needsArea && !attacks && !plug;

		/// <summary>
		/// The top-left cells of one candidate rectangle as sort keys, each cell once and only on the map (<paramref name="index"/> gives -1 off it).
		/// A key holds the squared distance from the footprint centre to the aim, then Y, then X, so every client sorts into the same order.
		/// </summary>
		public static void Collect(List<ulong> keys, bool[] seen, Func<CPos, int> index, PlaceAnywhereCA.Rect rect, CPos aim, CVec dims)
		{
			for (var y = rect.Y; y < rect.Y + rect.H; y++)
			{
				for (var x = rect.X; x < rect.X + rect.W; x++)
				{
					var i = index(new CPos(x, y));
					if (i < 0 || seen[i])
						continue;

					seen[i] = true;
					var dx = 2L * x + dims.X - 1 - 2 * aim.X;
					var dy = 2L * y + dims.Y - 1 - 2 * aim.Y;
					keys.Add(((ulong)(dx * dx + dy * dy) << 32) | ((ulong)(uint)(y + 32768) << 16) | (uint)(x + 32768));
				}
			}
		}

		/// <summary>The collected cells, nearest first. Plain keys: the sort calls no comparer.</summary>
		public static CPos[] Sorted(List<ulong> keys)
		{
			var order = keys.ToArray();
			Array.Sort(order);

			var cells = new CPos[order.Length];
			for (var i = 0; i < order.Length; i++)
				cells[i] = new CPos((int)(order[i] & 0xFFFF) - 32768, (int)((order[i] >> 16) & 0xFFFF) - 32768);

			return cells;
		}

		/// <summary>One visit: at most <paramref name="budget"/> cells from the cursor. The first legal cell whose origin was not just lost wins;
		/// a lost one only when this visit finds no other.</summary>
		public static (CPos? Found, int Next) Scan(IReadOnlyList<CPos> cells, int next, int budget, Func<CPos, bool> legal, Func<CPos, bool> lost)
		{
			CPos? fallback = null;
			var end = Math.Min(cells.Count, next + Math.Max(1, budget));
			while (next < end)
			{
				var cell = cells[next++];
				if (!legal(cell))
					continue;

				if (!lost(cell))
					return (cell, next);

				fallback ??= cell;
			}

			return (fallback, next);
		}

		/// <summary>The cursor after a found cell: back to the nearest cell once per item (its order may not land), after that on from where it was.</summary>
		public static int Resume(bool rewound, int next) => rewound ? next : 0;

		public static bool UseRank(int rank, bool depot) => rank < 2 || (depot && rank == 2);

		public static bool OrdersSpent(int orders) => orders >= MaxNearestOrders;
	}

	partial class BaseBuilderQueueManagerCA
	{
		sealed class CrawlHoldState
		{
			public bool Rotate;
			public bool RankTried;
			public CPos? CleanRankTwo;
			public int OrderedAt = -1;
			public CPos OrderedCell;
			public ActorInfo Ordered;

			// The list build: the providers' rectangles and the aim of the tick the wait ended.
			public CPos Aim;
			public List<PlaceAnywhereCA.Rect> Rects;
			public int NextRect;
			public List<ulong> Keys;
			public bool[] Seen;

			public CPos[] Cells;
			public int Next;
			public bool Rewound;
			public int Orders;
			public bool Exhausted;
			public bool PaceKept;

#if CAMEO_DEV_LOGGING
			public int PaceVisits, PaceSteps;
			public int PaceVisit = -1;
			public int PaceLegal = -1, PaceNoneAt = -1;
			public string PacePhase;
			public long PaceUs;
			public void Sample(string phase, long start)
			{
				PaceSteps++;
				var us = (long)Stopwatch.GetElapsedTime(start).TotalMicroseconds;
				if (PacePhase == null || us > PaceUs)
				{
					PacePhase = phase;
					PaceUs = us;
				}
			}
#endif
		}

		readonly ConditionalWeakTable<ProductionItem, CrawlHoldState> crawlHolds = new();
		// Topic crawl_hold_01: "crawl_hold" already names the crawl log's no-aim hold rows.
		readonly BotDecisionReasonTracker crawlHoldLog = new("crawl_hold_01");
		AblationLatch ablateCrawlHold;
		bool CrawlHoldOn => baseBuilder.CrawlHoldArmed && !ablateCrawlHold.Off(player, AblationIds.CrawlHold01);

		// Set while the nearest cell is placed: the crawl ranking must not move it again.
		bool crawlHoldPlacing;

		CrawlHoldState CrawlHoldOf(ProductionItem item) => crawlHolds.GetValue(item, static _ => new CrawlHoldState());

		bool CrawlHoldApplies(ActorInfo actor) =>
			CrawlHoldOn && PlaceAnywhere02On && baseBuilder.RefineryLawProvider()?.CrawlAdvanceOnly == true
			&& CrawlHoldCA.Applies(RanksCrawl(actor.Name), baseBuilder.Info.VehiclesFactoryTypes.Contains(actor.Name),
				baseBuilder.Info.RefineryTypes.Contains(actor.Name), ExtendsArea(actor),
				actor.HasTraitInfo<RequiresBuildableAreaInfo>(), actor.HasTraitInfo<AttackBaseInfo>(), actor.HasTraitInfo<PlugInfo>());

		// The module's own clock for this item: the one the restart changes, for a war factory marked fragile too.
		bool CrawlHoldWaitEnded(ProductionItem item) =>
			ReadyWatchdogOn && (BaseFix02CA.HoldExpired(true, world.WorldTick, baseBuilder.CrawlReadyAt(item), baseBuilder.Info.ReadyWatchdogTicks)
				|| baseBuilder.ReadyOrderDeadline(item));

		// True = this visit is taken: the building was placed (active) or the pass goes on. False = today's path runs.
		bool TryCrawlHoldNearest(IBot bot, ProductionQueue queue, ProductionItem item, ActorInfo actor, string orderString, out bool active)
		{
			active = false;

#if CAMEO_DEV_LOGGING
			if (baseBuilder.PaceOn && item.Done && !IsRefineryItem(item.Item))
			{
				var trace = CrawlHoldOf(item);
				if (trace.PaceVisit != world.WorldTick)
				{
					trace.PaceVisits++;
					trace.PaceVisit = world.WorldTick;
				}
			}
#endif
			// CRAWL-PATH5-01: the planned spot first. It was chosen before the building was finished.
			if (TryCrawlPath5(bot, queue, item, actor, orderString, out active))
				return true;

			if (TryBuildForward(bot, queue, item, actor, orderString, out active))
				return true;

			var paced = Paced(item);
			if (!item.Done || !CrawlHoldApplies(actor) || (!CrawlHoldWaitEnded(item) &&
				(!paced || !ReadyPaceCA.Finish(world.WorldTick - baseBuilder.CrawlReadyAt(item), baseBuilder.PaceGap, baseBuilder.Info.ReadyWatchdogTicks))))
				return false;

			var state = CrawlHoldOf(item);
			if (state.Exhausted)
				return false;

			// The orders are spent and none is in flight: the pass is over.
			if (CrawlHoldCA.OrdersSpent(state.Orders))
			{
				CrawlHoldExhaust(queue, item, state);
				return false;
			}

			var frame = CurrentCrawl();
			if (CrawlOpenAim(frame) is not CPos aim || actor.TraitInfoOrDefault<BuildingInfo>() is not BuildingInfo bi)
				return false;

			defenseMaskActive = false;
			if (DeferPlaceAnywhereStep(queue))
			{
				KeepPendingAnywhere(queue, item, BuildingType.Building);
				return true;
			}

			// Both the ready and the pending lane enter here. Use a fresh domain, not an expired spread cursor.
			if (!state.RankTried)
			{
				CPos? choice = null;
				var variant = 0;
				var source = "native";
#if CAMEO_DEV_LOGGING
				var rankStart = Stopwatch.GetTimestamp();
#endif
				var more = RankReady(queue, item, actor, false, false, ref choice, ref variant, ref source, out var ranked, holdRank: true);
#if CAMEO_DEV_LOGGING
				state.Sample("rank", rankStart);
				if (ranked && choice.HasValue && state.PaceLegal < 0)
					state.PaceLegal = world.WorldTick;
#endif
				state.RankTried = !more;
				if (ranked && choice is CPos picked)
				{
					var isLink = baseBuilder.RefineryLawProvider()?.WantedLinkBuilding == actor.Name;
					var rank = frame.Evaluate(bi, picked, out _, out _, isLink);
					if (CrawlHoldCA.UseRank(rank, baseBuilder.IsRepairDepot(actor)))
					{
						state.Orders++;
						return PlaceHeldCell(bot, queue, item, actor, orderString, picked, true, out active);
					}

					if (rank == 2 && PreferUnlost(actor) && !LostHere(picked))
						state.CleanRankTwo = picked;
				}

				KeepPendingAnywhere(queue, item, BuildingType.Building);
				CrawlHoldLog(more ? "rank_deferred" : "rank_miss", item, choice, true);
				if (!paced || more)
				{
					CrawlHoldHeld(queue, item);
					return true;
				}
			}

			// One step per manager per tick, the same grant as the whole-area search.
			NotePlaceAnywhereStep();

			if (paced && state.CleanRankTwo is CPos last && world.WorldTick - baseBuilder.CrawlReadyAt(item) >= baseBuilder.Info.ReadyWatchdogTicks &&
				!LostHere(last) && EngineLegal(last, actor, bi, queue.Actor) && !baseBuilder.PlacementMasked(actor.Name, last) &&
				SpaceGapOk(actor, bi, last) && frame.Evaluate(bi, last, out _, out _, baseBuilder.RefineryLawProvider()?.WantedLinkBuilding == actor.Name) != 3)
			{
				state.CleanRankTwo = null;
				state.Orders++;
				return PlaceHeldCell(bot, queue, item, actor, orderString, last, true, out active);
			}

			if (paced)
			{
				while (state.Cells == null)
				{
					if (state.Rects == null)
					{
						state.Aim = aim;
						state.Rects = CrawlHoldRects(actor, bi);
						state.Keys = new List<ulong>();
						state.Seen = new bool[world.Map.MapSize.Width * world.Map.MapSize.Height];
					}

					var sort = state.NextRect >= state.Rects.Count;
					var charge = sort ? state.Keys.Count : 0;
					if (!sort)
						for (var k = state.NextRect; k < state.Rects.Count && k < state.NextRect + CrawlHoldCA.ProvidersPerVisit; k++)
							charge += state.Rects[k].Count;
					// An oversized single chunk stays on the original one-step path.
					if (charge > ReadyPaceCA.ListBudget)
						break;
					if (charge > baseBuilder.PaceListLeft)
					{
						KeepPendingAnywhere(queue, item, BuildingType.Building);
						CrawlHoldHeld(queue, item);
						return true;
					}

					baseBuilder.PaceListLeft -= Math.Max(1, charge);
#if CAMEO_DEV_LOGGING
					var listStart = Stopwatch.GetTimestamp();
#endif
					CrawlHoldListStep(item, actor, bi, aim, state);
#if CAMEO_DEV_LOGGING
					state.Sample(sort ? "sort" : "collect", listStart);
#endif
				}
			}

			if (state.Cells == null)
			{
				CrawlHoldListStep(item, actor, bi, aim, state);
				KeepPendingAnywhere(queue, item, BuildingType.Building);
				CrawlHoldHeld(queue, item);
				return true;
			}

			var link = baseBuilder.RefineryLawProvider()?.WantedLinkBuilding == actor.Name;
			bool LegalNear(CPos cell) => EngineLegal(cell, actor, bi, queue.Actor)
				&& !baseBuilder.PlacementMasked(actor.Name, cell)
				&& SpaceGapOk(actor, bi, cell)
				&& frame.Evaluate(bi, cell, out _, out _, link) != 3;

#if CAMEO_DEV_LOGGING
			var nearStart = Stopwatch.GetTimestamp();
#endif
			var grant = CrawlGrant();
			var step = CrawlHoldCA.Scan(state.Cells, state.Next, grant, LegalNear, LostHere);
			if (paced)
			{
				baseBuilder.PaceLegalLeft -= grant;
				while (step.Found == null && step.Next < state.Cells.Length && grant > 0 && baseBuilder.PaceLegalLeft >= grant)
				{
					baseBuilder.PaceLegalLeft -= grant;
					step = CrawlHoldCA.Scan(state.Cells, step.Next, grant, LegalNear, LostHere);
#if CAMEO_DEV_LOGGING
					state.PaceSteps++;
#endif
				}
			}
#if CAMEO_DEV_LOGGING
			state.Sample("nearest", nearStart);
			if (step.Found.HasValue && state.PaceLegal < 0)
				state.PaceLegal = world.WorldTick;
#endif
			state.Next = step.Next;
			if (state.CleanRankTwo is CPos kept && (step.Found != null || state.Next >= state.Cells.Length || (paced && world.WorldTick - baseBuilder.CrawlReadyAt(item) >= baseBuilder.Info.ReadyWatchdogTicks)) && LostCellLinkCA.UseKept(step.Found, kept, LegalNear, LostHere))
			{
				state.CleanRankTwo = null;
				state.Orders++;
				return PlaceHeldCell(bot, queue, item, actor, orderString, kept, true, out active);
			}

			if (step.Found is not CPos near)
			{
				if (state.Next >= state.Cells.Length)
					CrawlHoldExhaust(queue, item, state);
				else
				{
					KeepPendingAnywhere(queue, item, BuildingType.Building);
					CrawlHoldLog("nearest_searching", item, null, false);
				}

				CrawlHoldHeld(queue, item);
				return true;
			}

			// An order that does not land is searched again from the nearest cell, once.
			state.Next = CrawlHoldCA.Resume(state.Rewound, step.Next);
			state.Rewound = true;
			state.Orders++;
			return PlaceHeldCell(bot, queue, item, actor, orderString, near, false, out active);
		}

		bool PlaceHeldCell(IBot bot, ProductionQueue queue, ProductionItem item, ActorInfo actor, string orderString, CPos near, bool ranked, out bool active)
		{
			DropPendingAnywhere(queue);
			PlaceAnywhereReset();
			lastFrontBackPick = null;
			demandAdvisedDefense = false;
			CrawlHoldLog(ranked ? "rank_cell" : "nearest_cell", item, near, true);
			crawlHoldPlacing = true;
			try
			{
				active = FinishReadyPlacement(bot, queue, item, actor, null, BuildingType.Building, near, 0, orderString, false, false, 0, false, rankedHold: ranked);
			}
			finally
			{
				crawlHoldPlacing = false;
			}

			return true;
		}

		void CrawlHoldHeld(ProductionQueue queue, ProductionItem item) =>
			EmitQueueTransition(queue, queue.Actor, item, item.Item, BuildingType.Building,
				BotQueueTransitionKind.Held, BotQueueTransitionReason.CrawlHold);

		void CrawlHoldExhaust(ProductionQueue queue, ProductionItem item, CrawlHoldState state)
		{
			state.Exhausted = true;

#if CAMEO_DEV_LOGGING
			PaceNone(item);
#endif
			state.Cells = null;
			DropPendingAnywhere(queue);
			CrawlHoldLog("nearest_none", item, null, true);
		}

		// The list is built over several visits, so that no visit grows with the base: a slice of the providers per visit, then the sort in a visit of its own.
		void CrawlHoldListStep(ProductionItem item, ActorInfo actor, BuildingInfo bi, CPos aim, CrawlHoldState state)
		{
			var timed = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions is { Enabled: true };
			var started = timed ? Stopwatch.GetTimestamp() : 0L;
			if (state.Rects == null)
			{
				state.Aim = aim;
				state.Rects = CrawlHoldRects(actor, bi);
				state.Keys = new List<ulong>();
				state.Seen = new bool[world.Map.MapSize.Width * world.Map.MapSize.Height];
			}

			var exit = "list_collect";
			if (state.NextRect < state.Rects.Count)
			{
				var end = Math.Min(state.Rects.Count, state.NextRect + CrawlHoldCA.ProvidersPerVisit);
				while (state.NextRect < end)
					CrawlHoldCA.Collect(state.Keys, state.Seen, CrawlHoldIndex, state.Rects[state.NextRect++], state.Aim, bi.Dimensions);
			}
			else
			{
				exit = "list_sort";
				state.Cells = CrawlHoldCA.Sorted(state.Keys);
				state.Rects = null;
				state.Keys = null;
				state.Seen = null;
			}

			if (timed)
				CrawlHoldLog(exit, item, null, true, null, (int)Stopwatch.GetElapsedTime(started).TotalMicroseconds, state.Cells?.Length ?? state.Keys.Count);
		}

		List<PlaceAnywhereCA.Rect> CrawlHoldRects(ActorInfo actor, BuildingInfo bi)
		{
			var adjacent = actor.TraitInfo<RequiresBuildableAreaInfo>().Adjacent;
			var rects = new List<PlaceAnywhereCA.Rect>();
			foreach (var provider in PlaceAnywhereProviders())
			{
				var dims = provider.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
				rects.Add(PlaceAnywhereCA.CandidateRect(provider.Location.X, provider.Location.Y, dims.X, dims.Y,
					bi.Dimensions.X, bi.Dimensions.Y, adjacent));
			}

			return rects;
		}

		// A cell's place in a map-sized array, or -1 off the map: an off-map cell can never be legal and would only use up the grant.
		int CrawlHoldIndex(CPos cell)
		{
			if (!world.Map.Contains(cell))
				return -1;

			var uv = cell.ToMPos(world.Map);
			return uv.V * world.Map.MapSize.Width + uv.U;
		}

		// After every placement order: note it, and restart the watchdog once for a front order.
		void CrawlHoldNoteOrder(ProductionItem item, ActorInfo actor, int variant, CPos cell, string orderString, BuildingType type)
		{
			if (!CrawlHoldOn)
				return;

			var state = CrawlHoldOf(item);
			state.OrderedAt = world.WorldTick;
			state.OrderedCell = cell;
			state.Ordered = orderString == "PlaceBuilding" ? CrawlVariant(actor, variant) : null;
			if (!CrawlHoldApplies(actor) || state.Ordered?.TraitInfoOrDefault<BuildingInfo>() is not BuildingInfo bi || CurrentCrawl() is not { } frame)
				return;

			var link = type == BuildingType.BaseCrawl || baseBuilder.RefineryLawProvider()?.WantedLinkBuilding == actor.Name;
			var age = world.WorldTick - baseBuilder.CrawlReadyAt(item);
			if (frame.Evaluate(bi, cell, out _, out _, link) < 2 && baseBuilder.RestartCrawlReady(item))
				CrawlHoldLog("watchdog_restart", item, cell, true, age);
		}

		// No second order for the same item while one can still land. An ordered cell the engine now refuses has failed: search again at once.
		bool CrawlHoldOrderInFlight(ProductionQueue queue, ProductionItem item)
		{
			if (!CrawlHoldOn || !crawlHolds.TryGetValue(item, out var state) || state.OrderedAt < 0)
				return false;

			var legal = state.Ordered?.TraitInfoOrDefault<BuildingInfo>() is not BuildingInfo bi
				|| EngineLegal(state.OrderedCell, state.Ordered, bi, queue.Actor);
			if (CrawlHoldCA.OrderInFlight(world.WorldTick, state.OrderedAt, legal))
			{
				CrawlHoldLog("order_in_flight", item, state.OrderedCell, false);
				return true;
			}

			state.OrderedAt = -1;
			CrawlHoldLog(legal ? "order_overdue" : "order_failed", item, state.OrderedCell, true);
			return false;
		}

		// Decision-log line (topic crawl_hold_01): rotate, watchdog age and the exit taken; a list visit adds its time and cell count. Observation only.
		void CrawlHoldLog(string exit, ProductionItem item, CPos? cell, bool force, int? age = null, int? us = null, int cells = 0)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var line = crawlHoldLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), exit, force);
			if (line == null)
				return;

			line.Str("item", item.Item).Bool("rotate", CrawlHoldOf(item).Rotate)
				.Int("watchdog_age", age ?? world.WorldTick - baseBuilder.CrawlReadyAt(item));
			if (cell != null)
				line.Int("cell_x", cell.Value.X).Int("cell_y", cell.Value.Y);

			if (us != null)
				line.Int("us", us.Value).Int("cells", cells);

			sink.Commit(line);
		}
	}
}
