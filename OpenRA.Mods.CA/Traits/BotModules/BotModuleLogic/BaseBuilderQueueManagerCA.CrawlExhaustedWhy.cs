#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// CRAWL-FIX-E X4 (crawl_search_exhausted_why; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_01/_02, review K1/K2), DEV only and only while the crawl decision log is active: why the forward search
	// of a crawl link was proven exhausted. Observation only: nothing here changes an order, a cell, a random draw or a counter the search decides with. A release build compiles none of it.
	partial class BaseBuilderQueueManagerCA
	{
		// K2: the first cause of a placement-test refusal, at most three O(footprint) lookups, first hit wins: an actor or building on a footprint tile (building influence, actor map),
		// terrain or resource the building may not stand on (the static terrain test the search already uses), not adjacent to buildable area (the engine's own adjacency test).
		int CrawlPlaceRefusalClass(CPos cell, ActorInfo actorInfo, BuildingInfo bi, Actor producer, bool distanceToBaseIsImportant)
		{
			var influence = world.WorldActor.TraitOrDefault<BuildingInfluence>();
			foreach (var t in bi.Tiles(cell))
			{
				if (!world.Map.Contains(t))
					continue;

				if ((influence != null && influence.AnyBuildingAt(t)) || world.ActorMap.AnyActorsAt(t))
					return BaseBuilderQueueEvalCA.PlaceRefusalClass(true, false, false);
			}

			if (!StaticallyPlaceable(cell, bi))
				return BaseBuilderQueueEvalCA.PlaceRefusalClass(false, true, false);

			return BaseBuilderQueueEvalCA.PlaceRefusalClass(false, false,
				distanceToBaseIsImportant && !bi.IsCloseEnoughToBase(world, player, actorInfo, producer, cell));
		}

		// CRAWL FULL COMMIT S1-b (checklist 02, C6), log only: the cause of the same placement-test refusal, by who or what holds the cell. First hit wins, in the order of the engine's own test:
		// an actor or a building (or its bib) on a footprint tile, named by its owner; then the ground (a refusing tile with a resource on the footprint = resource, else terrain); then not adjacent
		// to buildable area. Read for the DEV log only: it may see an occupant the bot cannot, so no decision may ever read this value.
		int CrawlRefusedCauseOf(CPos cell, ActorInfo actorInfo, BuildingInfo bi, Actor producer, bool distanceToBaseIsImportant)
		{
			var influence = world.WorldActor.TraitOrDefault<BuildingInfluence>();
			foreach (var t in bi.Tiles(cell))
			{
				if (!world.Map.Contains(t))
					continue;

				var occupant = world.ActorMap.GetActorsAt(t).FirstOrDefault() ?? influence?.GetBuildingsAt(t).FirstOrDefault();
				if (occupant != null)
					return CrawlOccupantCause(occupant);
			}

			if (!StaticallyPlaceable(cell, bi))
			{
				var resources = world.WorldActor.TraitOrDefault<IResourceLayer>();
				var onResource = false;
				if (resources != null)
					foreach (var t in bi.Tiles(cell))
						onResource |= world.Map.Contains(t) && resources.GetResource(t).Type != null;

				return CrawlRefusedCause.OfGround(true, onResource, false);
			}

			return CrawlRefusedCause.OfGround(false, false,
				distanceToBaseIsImportant && !bi.IsCloseEnoughToBase(world, player, actorInfo, producer, cell));
		}

		int CrawlOccupantCause(Actor a)
		{
			// CLEAR-PLAN-CELLS-01 1a: the shared occupant classifier (PlanCellOccupant), the same relation the planned-cell rule reads.
			var relation = PlanCellOccupant.Of(player, a);
			return CrawlRefusedCause.OfOccupant(relation == PlanCellOccupant.Relation.Own, relation == PlanCellOccupant.Relation.Ally, relation == PlanCellOccupant.Relation.Enemy);
		}

		// X4: the extras of one exhausted verdict, computed once per verdict (not per candidate): the link's footprint size, and the cheapest OTHER crawl-link type of this queue category whose
		// footprint would have been legal (placement test and adjacency) AND forward (AdvancesFrontier with that footprint) at the first refused cell or at the first legal (not forward) cell.
		// At most two cells x the link types of the faction (fewer than 6) placement tests.
		CrawlDecisionLog.ExhaustedExtras CrawlExhaustedExtras(string actorType, Actor producer, bool distanceToBaseIsImportant, IReadOnlyList<CPos> frontierTiles, CPos aim,
			BaseBuilderQueueEvalCA.CrawlSearchStats stats)
		{
			var tiles = world.Map.Rules.Actors.TryGetValue(actorType, out var linkInfo) && linkInfo.TraitInfoOrDefault<BuildingInfo>() is { } linkBuilding
				? linkBuilding.Tiles(new CPos(0, 0)).Count()
				: 0;

			var refusedCell = stats?.FirstRefusedPlace;
			var legalCell = stats?.FirstLegal;
			string alt = null;
			var altCost = int.MaxValue;
			if (refusedCell.HasValue || legalCell.HasValue)
			{
				var seen = new HashSet<string>();
				foreach (var queue in OpenRA.Mods.CA.AIUtils.FindQueues(player, Category))
				{
					foreach (var item in queue.BuildableItems())
					{
						if (item.Name == actorType || !seen.Add(item.Name) || !BaseBuilderQueueEvalCA.IsCrawlLinkType(item, baseBuilder.ManagedBunkerType(item.Name), baseBuilder.CreepCrawlOn))
							continue;

						var cost = item.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
						if (alt != null && cost >= altCost)
							continue;

						var bi = item.TraitInfo<BuildingInfo>();
						if (AltLinkFits(item, bi, refusedCell, producer, distanceToBaseIsImportant, frontierTiles, aim)
							|| AltLinkFits(item, bi, legalCell, producer, distanceToBaseIsImportant, frontierTiles, aim))
						{
							alt = item.Name;
							altCost = cost;
						}
					}
				}
			}

			return new CrawlDecisionLog.ExhaustedExtras(tiles, alt ?? "");
		}

		bool AltLinkFits(ActorInfo item, BuildingInfo bi, CPos? cell, Actor producer, bool distanceToBaseIsImportant, IReadOnlyList<CPos> frontierTiles, CPos aim) =>
			cell.HasValue
			&& world.CanPlaceBuilding(cell.Value, item, bi, null)
			&& (!distanceToBaseIsImportant || bi.IsCloseEnoughToBase(world, player, item, producer, cell.Value))
			&& BaseBuilderQueueEvalCA.AdvancesFrontier(bi.Tiles(cell.Value), frontierTiles, aim);
	}
}
#endif
