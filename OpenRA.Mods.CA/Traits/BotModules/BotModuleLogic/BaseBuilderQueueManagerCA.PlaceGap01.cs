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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PLACE-ANYWHERE-GAP-01 (PT1213-PLACE; Orchestrator ruling 12-14; USER 12-14: "always leave at least 1 cell between buildings"; row place_gap_01).
	// The M6-A 6v6 showed the READY watchdog handing a building to PLACE-ANYWHERE, whose search had no spacing rule, so buildings were placed edge to edge.
	// 1. LEGALITY: a footprint may not touch a building of ANY owner (a ring of PlaceGapCA.MinGapCells around it is free of buildings). It is the last admission test of every
	//    placement search: the preferred path (findPos and its advisor, crawl and legal-cell lists) and PlaceAnywhereSearch. Walls (line build) and gates are exempt on both
	//    sides. The advisor's own gap of 2 on the preferred path and the re-ranking are unchanged: a wider spread stays a preference, the 1 cell is the clamp.
	//    USER 12-14 amendment: a NON-fragile building never drops the gap; when the rear is full its search widens over the whole build area, toward the enemy, never zone-refused.
	//    A FRAGILE building (baseBuilder.IsFragileType: traits and templates, no type list) stays in the protected rear (a cell no nearer the enemy than the base centre) and is never
	//    placed forward: a gap-legal rear cell first; with none, a rear cell without the gap. The decision log (topic place_anywhere) names the reason per placement:
	//    gap_kept, forward_widened, fragile_gap_skipped.
	// 2. A whole-area pass that ends with no legal cell is "really no legal space": it falls into the existing failure path (failure budget, cancel and refund, no-space ban),
	//    also when the pass was started by the READY watchdog (before: that case returned and held the item READY for ever).
	// 3. PRECHECK: that verdict is also remembered per footprint size. A building with a full-rectangle footprint at least as large, with the same buildable-area rule and
	//    terrain, is not picked or queued until the ban window (NoSpaceBanTicks, or a new base provider) ends. No search: it reads the verdict that was just computed.
	// Row off = placement legality as before, bit for bit.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablatePlaceGap;
		bool PlaceGapOn => baseBuilder.PlaceGapArmed && !ablatePlaceGap.Off(player, AblationIds.PlaceGap01);

		Func<CPos, bool> gapBlockedAt;

		// Walls and gates do not take part in the gap: a wall line is meant to touch.
		static bool GapExempt(ActorInfo info) =>
			info.HasTraitInfo<LineBuildInfo>() || info.HasTraitInfo<LineBuildNodeInfo>() || info.HasTraitInfo<GateInfo>();

		bool GapBlockedAt(CPos cell)
		{
			if (!world.Map.Contains(cell) || !world.ActorMap.AnyActorsAt(cell))
				return false;

			foreach (var a in world.ActorMap.GetActorsAt(cell))
				if (!a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>() && !GapExempt(a.Info))
					return true;

			return false;
		}

		/// <summary>The last admission test of every placement search: the footprint at <paramref name="cell"/> keeps a free ring of 1 cell to every other building.</summary>
		bool SpaceGapOk(ActorInfo actorInfo, BuildingInfo bi, CPos cell)
		{
			if (!PlaceGapOn || bi.AllowInvalidPlacement || GapExempt(actorInfo))
				return true;

			gapBlockedAt ??= GapBlockedAt;
			return PlaceGapCA.RingFree(bi.Tiles(cell), PlaceGapCA.MinGapCells, gapBlockedAt);
		}

		// USER 12-14 amendment: non-fragile buildings always keep the gap and widen toward the enemy; a fragile one stays in the rear and may skip the gap only there.
		// The pass of one READY item runs phase 0 (gap) and, for a fragile item with no gap-legal rear cell, phase 1 (rear, no gap).
		int placeGapPhase;
		bool placeGapFragile;
		CPos placeGapBase;
		CPos? placeGapAnchor;
		string placeGapReason;

		bool PlaceAnywhereGapOk(ActorInfo actorInfo, BuildingInfo bi, CPos cell)
		{
			if (!PlaceGapOn)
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

		// PRECHECK memo: (rectangle w, h, legality class, ban end tick, base providers when it was set).
		readonly List<(int W, int H, string Class, int Until, int Providers)> noGapSpace = new();

		static bool FullRectangle(BuildingInfo bi, out int w, out int h)
		{
			w = bi.Dimensions.X;
			h = bi.Dimensions.Y;
			return w > 0 && h > 0 && bi.Tiles(new CPos(0, 0)).Count() == w * h;
		}

		// The legality class: the same buildable-area adjacency and the same terrain rule. Two footprints of one class need the same kind of cell.
		// A fragile building's verdict (no rear cell, with or without the gap) is not a non-fragile one (no cell anywhere with the gap): the classes never share a memo.
		string LegalityClass(ActorInfo info, BuildingInfo bi)
		{
			var area = info.TraitInfoOrDefault<RequiresBuildableAreaInfo>();
			return (baseBuilder.IsFragileType(info.Name) ? "F|" : "N|") + (area == null ? "-" : "A" + area.Adjacent) + "|" + string.Join(",", bi.TerrainTypes.OrderBy(t => t, StringComparer.Ordinal));
		}

		/// <summary>The whole-area pass of this visit ended with no legal cell: remember the footprint size (row place_gap_01 only).</summary>
		void NoteNoGapSpace(ActorInfo actorInfo)
		{
			if (!PlaceGapOn)
				return;

			var bi = actorInfo.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null || !FullRectangle(bi, out var w, out var h))
				return;

			var klass = LegalityClass(actorInfo, bi);
			noGapSpace.RemoveAll(e => e.W == w && e.H == h && e.Class == klass);
			noGapSpace.Add((w, h, klass, world.WorldTick + baseBuilder.Info.NoSpaceBanTicks, world.ActorsHavingTrait<BaseProvider>().Count(a => a.Owner == player)));
		}

		/// <summary>True while a footprint no larger than this one had no legal cell anywhere (and no new base provider has appeared since).</summary>
		bool NoGapSpaceFor(string name)
		{
			if (!PlaceGapOn || noGapSpace.Count == 0 || !world.Map.Rules.Actors.TryGetValue(name, out var info))
				return false;

			var bi = info.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null || bi.AllowInvalidPlacement || GapExempt(info))
				return false;

			var full = FullRectangle(bi, out var w, out var h);
			var klass = LegalityClass(info, bi);
			var providers = -1;
			for (var i = noGapSpace.Count - 1; i >= 0; i--)
			{
				var e = noGapSpace[i];
				if (world.WorldTick >= e.Until)
				{
					noGapSpace.RemoveAt(i);
					continue;
				}

				if (!PlaceGapCA.NoSpaceDominates(e.W, e.H, w, h, full, klass == e.Class))
					continue;

				if (providers < 0)
					providers = world.ActorsHavingTrait<BaseProvider>().Count(a => a.Owner == player);

				if (BaseFix02CA.BanActive(true, world.WorldTick, e.Until, providers, e.Providers))
					return true;
			}

			return false;
		}

		// The READY watchdog's hand-off left the preferred scan incomplete, so a failed hand-off was never a verdict. With the row on, a whole-area pass that ended with no legal cell IS one.
		bool PlaceGapVerdictIsFinal => PlaceGapOn && placeAnywhereRan && placeAnywhereComplete && !placeAnywhereFound;
	}
}
