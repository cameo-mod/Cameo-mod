#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// REF-SITE-PROTECT-01 (row ref_site_protect_01), the planner side (USER 12-23, game fecabca2: "the GDI bot blocks the blue tiberium field with factories").
	// Every field that is in demand, has no own refinery standing or on the way, and is in build reach (the flush owner keeps a scan for it) is listed: home base
	// included, from the first placement on. Until its scan has a verdict the field's two gap rings stay free; with a Placeable verdict its best legal site stays free,
	// with one cell around it for the dock and the harvester approach; a tested None protects nothing. Every such field is listed, none is skipped: the number is bounded by
	// the anchors of the map, and the sites and the rings are the flush-site owner's bounded snapshot (one site and two set references per field). No map of its own.
	public partial class ExpansionPlannerBotModule
	{
		const int RefSiteApproachCells = 1;

		readonly List<RefineryFlushCell> refSiteLegal = new();
		readonly List<CPos> refSiteTopLefts = new();
		readonly HashSet<int> refSiteZones = new();
#if CAMEO_DEV_LOGGING
		readonly Dictionary<int, (RefineryFlushVerdict Verdict, int Mode, CPos Cell)> refSiteRowsDev = new();
#endif

		/// <summary>The flush pass scans the fields in demand before the fields without demand (the rebuild budget is one field per replan).</summary>
		bool RefSiteDemandFirst => baseBuilders?.FirstOrDefault(t => t.IsTraitEnabled())?.RefSiteProtectArmed == true;

		bool RefSiteWaits(int a, int tick) =>
			a >= 0 && a < anchors.Count && a < anchorFieldIds.Length && anchorFieldIds[a] >= 0
				&& DemandVerdict(a) == RefineryDemand.Verdict.Demand && RefineryFirstOpen(a, tick);

		void IBotExpansionTargetProvider.RefSiteProtect(RefSiteProtectCA into)
		{
			if (!LawActive || !RefDemandZones || !RefineryFlushOn || flushBi == null)
				return;

			var min = new CVec(int.MaxValue, int.MaxValue);
			var max = new CVec(int.MinValue, int.MinValue);
			foreach (var tile in flushBi.Footprint)
				if (tile.Value != OpenRA.Mods.Common.Traits.FootprintCellType.Empty)
				{
					min = new CVec(System.Math.Min(min.X, tile.Key.X), System.Math.Min(min.Y, tile.Key.Y));
					max = new CVec(System.Math.Max(max.X, tile.Key.X), System.Math.Max(max.Y, tile.Key.Y));
				}

			if (min.X > max.X)
				return;

			min -= new CVec(RefSiteApproachCells, RefSiteApproachCells);
			max += new CVec(RefSiteApproachCells, RefSiteApproachCells);

			// The law's kept claim order first (its own nearest-first rank), then every other anchor.
			var tick = world.WorldTick;
			refSiteZones.Clear();
			foreach (var a in keptClaimOrder)
				RefSiteProtectAnchor(into, a, tick, min, max);

			for (var a = 0; a < anchors.Count; a++)
				RefSiteProtectAnchor(into, a, tick, min, max);
		}

		// MATCH_LOG_ROWS_02 (DEV rows only): the same best site as RefSiteProtectAnchor protects, for one claim field. Reads the owner's finished scan; starts none.
		bool IBotExpansionTargetProvider.RefSiteBest(int claimFieldId, out CPos site, out int gap)
		{
			site = default;
			gap = -1;
			if (!LawActive || !RefineryFlushOn || flushBi == null || claimFieldId < 0)
				return false;

			var key = FlushClaimKey(claimFieldId);
			if (flushSites.Verdict(key, out _) != RefineryFlushVerdict.Placeable)
				return false;

			refSiteLegal.Clear();
			flushSites.LegalCells(key, refSiteLegal);
			var best = RefSiteProtectCA.Best(refSiteLegal);
			if (best < 0)
				return false;

			site = refSiteLegal[best].TopLeft;
			gap = refSiteLegal[best].Gap;
			return true;
		}

		void RefSiteProtectAnchor(RefSiteProtectCA into, int a, int tick, CVec min, CVec max)
		{
			// In demand (not served, not capped, in radius, reachable), nothing of ours standing in any zone of the field and nothing on the way. Each zone once.
			if (!RefSiteWaits(a, tick) || !refSiteZones.Add(anchorFieldIds[a]))
				return;

			var zone = anchorFieldIds[a];
			var key = FlushClaimKey(zone);
			var verdict = flushSites.Verdict(key, out _);

			// A finished None (candidates tested, all refused) has no site to protect, and is no reason to close the rings. The DEV row still shows it.
			if (verdict == RefineryFlushVerdict.None)
			{
				RefSiteProtectRow(zone, key, verdict, 0, default);
				return;
			}

			if (verdict == RefineryFlushVerdict.Placeable)
			{
				// The best legal site: the smallest gap that is not fallback-only, in the owner's order (nearest the frontier first); a fallback-only one if there is no other.
				refSiteLegal.Clear();
				flushSites.LegalCells(key, refSiteLegal);
				var best = RefSiteProtectCA.Best(refSiteLegal);

				if (best >= 0)
				{
					refSiteTopLefts.Clear();
					refSiteTopLefts.Add(refSiteLegal[best].TopLeft);
					into.AddSites(refSiteTopLefts, min, max);
					RefSiteProtectRow(zone, key, verdict, 1, refSiteLegal[best].TopLeft);
					return;
				}
			}

			// No verdict yet (Pending), or a Placeable verdict whose live list is empty while a rescan runs: the two gap rings. A field with no scan entry at all is not in
			// build reach (no own tile near it) and is not listed.
			if (flushSites.Zones(key, out var zone0, out var zone1))
			{
				into.AddZone(zone0 as IReadOnlySet<CPos>, zone1 as IReadOnlySet<CPos>);
				RefSiteProtectRow(zone, key, verdict, 2, default);
			}
			else
				RefSiteProtectRow(zone, key, verdict, 3, default);
		}

		// DEV only: one row per zone when its verdict or what is protected changes. protect = site x,y | rings | none (tested None) | no_scan (not in build reach).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefSiteProtectRow(int zone, long key, RefineryFlushVerdict verdict, int mode, CPos cell)
		{
#if CAMEO_DEV_LOGGING
			if (refSiteRowsDev.TryGetValue(zone, out var last) && last.Verdict == verdict && last.Mode == mode && last.Cell == cell)
				return;

			refSiteRowsDev[zone] = (verdict, mode, cell);
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				return;

			var stats = flushSites.Stats(key);
			var protect = mode == 1 ? $"site {cell.X},{cell.Y}" : mode == 2 ? "rings" : mode == 3 ? "no_scan" : "none";
			Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} REF-SITE-PROTECT zone {zone} verdict {verdict} candidates {stats.Candidates} tested {stats.Tested} protect {protect} at tick {world.WorldTick}");
#endif
		}
	}
}
