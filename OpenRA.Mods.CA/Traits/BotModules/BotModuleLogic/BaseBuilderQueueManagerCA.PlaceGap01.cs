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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PLACE-ANYWHERE-GAP-01 (PT1213-PLACE; Orchestrator ruling 12-14; USER 12-14: "always leave at least 1 cell between buildings"; row place_gap_01).
	// The M6-A 6v6 showed the READY watchdog handing a building to PLACE-ANYWHERE, whose search had no spacing rule, so buildings were placed edge to edge.
	// 1. LEGALITY: a footprint may not touch a building of ANY owner (a ring of PlaceGapCA.MinGapCells around it is free of buildings). It is the last admission test of every
	//    placement search: the preferred path (findPos and its advisor, crawl and legal-cell lists) and PlaceAnywhereSearch. Walls (line build) and gates are exempt on both
	//    sides. The advisor's own gap of 2 on the preferred path and the re-ranking are unchanged: a wider spread stays a preference, the 1 cell is the clamp.
	//    A completed preferred pass can yield to engine legality. Fragile items first complete a rear pass without the gap.
	//    A FRAGILE building (baseBuilder.IsFragileType: traits and templates, no type list) stays in the protected rear (a cell no nearer the enemy than the base centre) and is never
	//    placed forward during the preferred passes: a gap-legal rear cell first; with none, a rear cell without the gap. The decision log names the preferred reason:
	//    gap_kept, forward_widened, fragile_gap_skipped.
	// 2. A whole-area pass that ends with no legal cell is "really no legal space": it falls into the existing failure path (failure budget, cancel and refund, no-space ban),
	//    also when the pass was started by the READY watchdog (before: that case returned and held the item READY for ever).
	//    The gap counts real structures of any owner (a Building with a selection trait: civilian, tech, allied, enemy). Trees, rocks and decorations are terrain: no gap.
	// (A per-footprint "no space" memo was part 3 of 390a45c7; Fable's review R_PLACE_ANYWHERE_GAP_01_390A45C7_FABLE_01 F1/F2 removed it. The existing per-item no-space ban stands.
	//  A full no-gap rear miss can enter the unrestricted final pass.)
	// Row off = placement legality as before, bit for bit.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablatePlaceGap;
		bool PlaceGapOn => baseBuilder.PlaceGapArmed && !ablatePlaceGap.Off(player, AblationIds.PlaceGap01);

		Func<CPos, bool> gapBlockedAt;
		readonly Dictionary<BuildingInfo, CPos[]> gapRings = [];

		// Walls and gates do not take part in the gap: a wall line is meant to touch.
		static bool GapExempt(ActorInfo info) =>
			info.HasTraitInfo<LineBuildInfo>() || info.HasTraitInfo<LineBuildNodeInfo>() || info.HasTraitInfo<GateInfo>();

		// A real structure: a Building that is selectable (walls and the other exempt ones aside). Trees, rocks and their husks carry Building for their footprint but no
		// selection trait: they are terrain to the gap, like cliffs (Orchestrator ruling 12-14, F3). Traits only, no type list.
		static bool IsGapStructure(ActorInfo info) =>
			info.HasTraitInfo<BuildingInfo>() && info.HasTraitInfo<ISelectableInfo>() && !GapExempt(info);

		bool GapBlockedAt(CPos cell)
		{
			if (!world.Map.Contains(cell) || !world.ActorMap.AnyActorsAt(cell))
				return false;

			foreach (var a in world.ActorMap.GetActorsAt(cell))
				if (!a.IsDead && a.IsInWorld && IsGapStructure(a.Info))
					return true;

			return false;
		}

		/// <summary>The last admission test of every placement search: the footprint at <paramref name="cell"/> keeps a free ring of 1 cell to every other building.</summary>
		bool SpaceGapOk(ActorInfo actorInfo, BuildingInfo bi, CPos cell)
		{
			if (!PlaceGapOn || bi.AllowInvalidPlacement || GapExempt(actorInfo))
				return true;

			gapBlockedAt ??= GapBlockedAt;
			var size = bi.Dimensions;
			// Translation and footprint construction normally commute. Retain the old walk if
			// either the relative ring or translated footprint crosses the packed CPos boundary.
			if (new CPos(size.X, size.Y) - CPos.Zero != size || new CPos(cell.X + size.X, cell.Y + size.Y) - cell != size)
				return PlaceGapCA.RingFree(bi.Tiles(cell), PlaceGapCA.MinGapCells, gapBlockedAt);

			if (!gapRings.TryGetValue(bi, out var ring))
				gapRings.Add(bi, ring = PlaceGapCA.RingOffsets(bi.Tiles(CPos.Zero), PlaceGapCA.MinGapCells));

			return PlaceGapCA.RingFree(cell, ring, gapBlockedAt);
		}

		// In the preferred passes, non-fragile items retain the gap and fragile items retain the rear.
		// The pass of one READY item runs phase 0 (gap) and, for a fragile item with no gap-legal rear cell, phase 1 (rear, no gap).
		int placeGapPhase;
		bool placeGapFragile;
		CPos placeGapBase;
		CPos? placeGapAnchor;
		string placeGapReason;

		bool PlaceAnywhereGapOk(ActorInfo actorInfo, BuildingInfo bi, CPos cell)
		{
			// A cell failing spacing, legality or refinery reservations cannot
			// invalidate a saturation verdict. Check the temporary plan last.
			if (!PlaceAnywhereSpacingOk(actorInfo, bi, cell))
				return false;

			if (!defenseMaskActive || !BaseBuilderBotModuleCA.CrawlFootprintBlocked(
				defenseProvider?.CrawlPlannedFootprintCells, bi, cell))
				return true;

			crawlPassRejected = true;
			return false;
		}

		bool PlaceAnywhereSpacingOk(ActorInfo actorInfo, BuildingInfo bi, CPos cell)
		{
			if (!PlaceGapOn && !placeGapFragile)
				return true;

			if (!placeGapFragile)
				return SpaceGapOk(actorInfo, bi, cell);

			return PlaceGapCA.IsRear(cell, placeGapBase, placeGapAnchor) && (placeGapPhase == 1 || SpaceGapOk(actorInfo, bi, cell));
		}


		/// <summary>The decision-log reason of a cell the whole-area pass found: gap_kept, forward_widened (non-fragile, nearer the enemy than the base centre) or fragile_gap_skipped.</summary>
		string PlaceGapReasonFor(CPos cell, bool skippedGap)
		{
			if (skippedGap)
				return "fragile_gap_skipped";

			return !PlaceGapCA.IsRear(cell, placeGapBase, placeGapAnchor) ? "forward_widened" : "gap_kept";
		}

		// The READY watchdog's hand-off left the preferred scan incomplete, so a failed hand-off was never a verdict. With the row on, a whole-area pass that ended with no legal cell IS one.
		bool PlaceGapVerdictIsFinal => PlaceGapOn && placeAnywhereRan && placeAnywhereComplete && !placeAnywhereFound;
	}
}
