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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string PerfBbLaneB = "perf_bb_lane_b";
	}

	partial class BaseBuilderQueueManagerCA
	{
		readonly record struct PlacementInputs(string Item, Actor Producer, CPos Center, CPos Target,
			int MinRange, int MaxRange, int Distance, bool CheckAdjacency, bool SortMax, bool DefenseGap,
			CPos? AnchorTieBreak, bool AnchorOrder, bool BypassAdvisor, int Gap, IBotPlacementAdvisor Ranker);

		sealed class PendingPlacement
		{
			public ProductionItem Item;
			public PlacementInputs Inputs;
			public int OwnVersion;
			public int Visits;
			public int Variant;
			public PlacementSearchCursor Cursor;
		}

		Dictionary<ProductionQueue, PendingPlacement> pendingPlacements;
		ProductionQueue placementQueue;
		ProductionItem placementItem;
		bool placementTriedThisVisit;
		bool placementYield;
		IBotOwnAssets placementOwnAssets;
		AblationLatch ablatePlacementVisits;

		bool VisitPlacementQueue(IBot bot, ProductionQueue queue)
		{
			placementQueue = queue;
			placementItem = null;
			placementTriedThisVisit = false;
			placementYield = false;
			var active = TickQueue(bot, queue);
			if (!placementYield)
				pendingPlacements?.Remove(queue);

			placementQueue = null;
			placementItem = null;
			return active;
		}

		void ResumePlacementSearches(IBot bot)
		{
			if (pendingPlacements == null || pendingPlacements.Count == 0)
				return;

			var pendingQueues = AIUtils.FindQueues(player, Category)
				.Where(q => pendingPlacements.TryGetValue(q, out var search) && ReferenceEquals(q.AllQueued().FirstOrDefault(), search.Item)).ToArray();
			foreach (var queue in pendingPlacements.Keys.ToArray())
				if (!pendingQueues.Contains(queue))
					pendingPlacements.Remove(queue);

			if (pendingQueues.Length == 0)
				return;

			playerBuildings = world.ActorsHavingTrait<Building>().Where(a => a.Owner == player).ToArray();
			foreach (var queue in pendingQueues)
				VisitPlacementQueue(bot, queue);
		}

		PendingPlacement PlacementSearchFor(PlacementInputs inputs)
		{
			if (!baseBuilder.PerfBbLaneBArmed || placementItem == null || placementTriedThisVisit
				|| ablatePlacementVisits.Off(player, AblationIds.PerfBbLaneB))
				return null;

			placementOwnAssets ??= player.PlayerActor.TraitsImplementing<IBotOwnAssets>().FirstOrDefault();
			if (placementOwnAssets?.Armed != true)
				return null;

			placementTriedThisVisit = true;
			pendingPlacements ??= [];
			if (!pendingPlacements.TryGetValue(placementQueue, out var search) || !ReferenceEquals(search.Item, placementItem))
			{
				search = new PendingPlacement { Item = placementItem };
				pendingPlacements[placementQueue] = search;
			}

			var version = placementOwnAssets.Version;
			if (search.Inputs != inputs || search.OwnVersion != version)
			{
				search.Inputs = inputs;
				search.OwnVersion = version;
				search.Cursor = null;
			}

			// A static input change restarts traversal, but cannot extend the READY item's visit cap.
			search.Visits++;
			return search;
		}

		void PlacementVisitLog(string item, int visits, int repicks, bool fallback)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("perf_bb_lane_b", world.WorldTick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("item", item)
				.Int("visits", visits).Int("repicks", repicks).Int("fallbacks", fallback ? 1 : 0));
#endif
		}
	}

	// The input is already in the original stable (or seeded shuffled) order. Population
	// tests each distinct cell once. Final revalidation and the exceptional exact fallback
	// use current legality, so changes between visits can deterministically change the pick.
	public sealed class PlacementSearchCursor(CPos[] cells, int limit, bool ranked)
	{
		public const int TestsPerVisit = 64;
		public const int VisitCap = 8;
		readonly List<CPos> shortlist = [];
		readonly HashSet<CPos> scanned = [];
		int offset;

		public CPos[] Cells => cells;

		public bool Visit(Func<CPos, bool> legal, Func<IReadOnlyList<CPos>, CPos?> rank, int visits,
			out CPos? selected, out int repicks, out bool fallback)
		{
			selected = null;
			repicks = 0;
			fallback = false;
			if (visits < VisitCap)
			{
				var end = offset + Math.Min(TestsPerVisit, cells.Length - offset);
				for (; offset < end && shortlist.Count < limit; offset++)
				{
					var cell = cells[offset];
					if (scanned.Add(cell) && legal(cell))
						shortlist.Add(cell);
				}

				if (offset < cells.Length && shortlist.Count < limit)
					return false;
			}

			var finalChecks = new Dictionary<CPos, bool>();
			bool Revalidate(CPos cell)
			{
				if (!finalChecks.TryGetValue(cell, out var valid))
				{
					valid = legal(cell);
					finalChecks.Add(cell, valid);
				}

				return valid;
			}

			if (visits < VisitCap)
				while (shortlist.Count > 0)
				{
					var candidate = rank(shortlist) ?? shortlist[0];
					if (Revalidate(candidate))
					{
						selected = candidate;
						return true;
					}

					shortlist.Remove(candidate);
					repicks++;
				}

			fallback = true;
			shortlist.Clear();
			foreach (var cell in cells)
				if (Revalidate(cell) && !shortlist.Contains(cell))
				{
					shortlist.Add(cell);
					if (!ranked || shortlist.Count >= limit)
						break;
				}

			if (shortlist.Count > 0)
				selected = rank(shortlist) ?? shortlist[0];

			return true;
		}
	}
}
