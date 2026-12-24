#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PLACEMENT-SCAN-NARROW-01 (row placement_scan_narrow_01): the scan for legal cells skips cells that cannot end up in the caller's list. Same list, same order.
	partial class BaseBuilderQueueManagerCA
	{
		readonly PlacementScanNarrow scanNarrow = new();

		bool PlacementScanNarrowOn => baseBuilder.PlacementScanNarrowArmed;

		PlacementScanNarrow NarrowScan(BuildingInfo bi, RequiresBuildableAreaInfo area, bool plainBaseContact, bool allyBuild, Actor producer, CPos centre,
			CVec[] footprint, int? reachCells)
		{
			// A legal cell on the crawl plan sets defenseCrawlRejected in AdvisorLegalCells, wherever it lies, and later steps read that flag.
			// So a reach limit still tests the cells that touch the plan. They never reach the caller: the defence mask removes them.
			var plan = reachCells.HasValue && defenseMaskActive ? defenseProvider?.CrawlPlannedFootprintCells : null;
			Func<CPos, bool> onPlan = plan is { Count: > 0 } ? cell => BaseBuilderBotModuleCA.CrawlFootprintBlocked(plan, bi, cell) : null;

			scanNarrow.Begin(centre, Math.Max(baseBuilder.Info.MaxBaseRadius, baseBuilder.Info.MaximumDefenseRadius), footprint, reachCells, onPlan);
			if (!plainBaseContact)
				return scanNarrow;

			// The same actors that AnyProvider accepts. Their rectangles may be larger than their cells: the full test still decides.
			scanNarrow.LimitToBase();
			foreach (var pair in world.ActorsWithTrait<GivesBuildableArea>())
			{
				var actor = pair.Actor;
				var grant = pair.Trait;
				if (!actor.IsInWorld || actor.OccupiesSpace == null || (actor.Owner != player
					&& (!allyBuild || actor.Owner.RelationshipWith(player) != PlayerRelationship.Ally)))
					continue;

				if ((grant.Info.OnlyAllowPlacementFromSelf && actor != producer) || !area.AreaTypes.Overlaps(grant.AreaTypes))
					continue;

				var minX = int.MaxValue;
				var minY = int.MaxValue;
				var maxX = int.MinValue;
				var maxY = int.MinValue;
				void Cover(CPos cell)
				{
					minX = Math.Min(minX, cell.X);
					minY = Math.Min(minY, cell.Y);
					maxX = Math.Max(maxX, cell.X);
					maxY = Math.Max(maxY, cell.Y);
				}

				// The two layers ProviderAt reads: the actor map (occupied cells) and the building layer (the whole footprint).
				foreach (var occupied in actor.OccupiesSpace.OccupiedCells())
					Cover(occupied.Cell);

				var building = actor.Info.TraitInfoOrDefault<BuildingInfo>();
				if (building != null)
					foreach (var tile in building.Footprint)
						Cover(actor.Location + tile.Key);

				if (minX <= maxX)
					scanNarrow.AddProvider(new CPos(minX, minY), new CPos(maxX, maxY), area.Adjacent);
			}

			return scanNarrow;
		}
	}
}
