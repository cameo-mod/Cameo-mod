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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REF-SITE-PROTECT-01 (row ref_site_protect_01, restraint; USER 12-23): at every field in demand that still waits for its refinery, no other building takes the best legal
	// refinery site (with one cell around it), or, while its scan has no verdict, lands on its gap rings. Read through PlacementMasked, the one mask every path asks, and
	// once more at the issue point on the footprint actually placed (a building variant or a preferred defence has another shape than the queue item).
	// Exits: the refinery stands or is on its way, the demand ends (both end the planner's listing), or the ready item has no other legal cell: its complete whole-area
	// search found none, so that one item runs unprotected for a while and the next search decides. The exit lives in the place-anywhere pass, so the row needs PlaceAnywhere.
	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateRefSiteProtect;
		public bool RefSiteProtectArmed => Info.RefSiteProtect01 && RefineryFirstArmed && PlaceAnywhereArmed && !ablateRefSiteProtect.Off(player, AblationIds.RefSiteProtect01);

		readonly RefSiteProtectCA refSiteProtect = new();
		readonly RefSiteWaivers<ProductionItem> refSiteWaivers = new();
		readonly List<CPos> refSiteTiles = new();
		int refSiteProtectTick = -RefSiteProtectCA.RefreshTicks;
		ProductionItem refSiteAsking;
		int refSiteAskTick = -1;
#if CAMEO_DEV_LOGGING
		int refSiteRowTick = -RefSiteWaivers<ProductionItem>.WaiverTicks;
		int refSiteRowFields = -1;
		int refSiteRowSites = -1;
		long refSiteKeepSig = long.MinValue;
		int refSiteRefusedSum;
		int refSiteRefusedRowTick = -RefSiteWaivers<ProductionItem>.WaiverTicks;
#endif

		/// <summary>
		/// Called at the start of a ready item's placement: the checks of this world tick are this item's, whatever actor name they carry (a variant or a preferred defence
		/// is checked under its own name). Only a waiver reads it. Cleared when the item's order is sent.
		/// </summary>
		public void RefSiteAsk(ProductionItem item)
		{
			if (!RefSiteProtectArmed)
				return;

			refSiteAsking = item;
			refSiteAskTick = world.WorldTick;
		}

		void RefSiteRefresh(int now)
		{
			if (now - refSiteProtectTick < RefSiteProtectCA.RefreshTicks)
				return;

#if CAMEO_DEV_LOGGING
			var checks = refSiteProtect.Checks;
			refSiteRefusedSum += refSiteProtect.Refused;
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			refSiteProtectTick = now;
			refSiteProtect.Clear();
			RefineryLawProvider()?.RefSiteProtect(refSiteProtect);
#if CAMEO_DEV_LOGGING
			// The cost of the refresh and the checks answered since the last one. One row when the listing changes, else at most one per 250 ticks; none while nothing is listed.
			var changed = refSiteProtect.Fields != refSiteRowFields || refSiteProtect.Sites != refSiteRowSites;
			if ((changed || (!refSiteProtect.IsEmpty && now - refSiteRowTick >= RefSiteWaivers<ProductionItem>.WaiverTicks)) && CameoTelemetry.Enabled(world))
			{
				var micros = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
				refSiteRowTick = now;
				refSiteRowFields = refSiteProtect.Fields;
				refSiteRowSites = refSiteProtect.Sites;
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} REF-SITE-PROTECT refresh {micros}us fields {refSiteProtect.Fields} sites {refSiteProtect.Sites} orders {refSiteProtect.Intents} checks_before {checks} at tick {now}");
			}

			// MATCH_LOG_ROWS_02: after the measurement above, so the refresh row does not include the cost of these rows.
			RefSiteKeepRows(now);
#endif
		}

		bool RefSiteTiles(ActorInfo building, CPos topLeft)
		{
			var bi = building.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null)
				return false;

			// The same walk as OverlapsCrawlPlan: the frozen footprint offsets, no iterator per cell.
			refSiteTiles.Clear();
			foreach (var tile in bi.Footprint)
				if (tile.Value != FootprintCellType.Empty)
					refSiteTiles.Add(topLeft + tile.Key);

			return refSiteTiles.Count > 0;
		}

		// `building` is the actor whose footprint is tested: the queue item in the searches, the actual variant at the issue point.
		readonly Dictionary<string, int> fragileRearStartUntil = new();

		internal bool FragileRearStartHeld(string item) =>
			fragileRearStartUntil.TryGetValue(item, out var until) && world.WorldTick < until;

		internal void HoldFragileRearStart(string item) => fragileRearStartUntil[item] = world.WorldTick + FragileRearCA.CancelPauseTicks;

		internal bool FragileRearRefinerySpace(ActorInfo building, CPos topLeft) => RefSiteProtected(building, topLeft, false);

		bool RefSiteProtected(ActorInfo building, CPos topLeft, bool allowWaiver = true)
		{
			if (!RefSiteProtectArmed || building == null || Info.RefineryTypes.Contains(building.Name))
				return false;

			var now = world.WorldTick;
			RefSiteRefresh(now);
			if (refSiteProtect.IsEmpty)
				return false;

			if (allowWaiver && refSiteAskTick == now && refSiteAsking != null && refSiteWaivers.Waived(refSiteAsking, now))
				return false;

			return RefSiteTiles(building, topLeft) && refSiteProtect.Blocks(refSiteTiles, now);
		}

		/// <summary>
		/// The exit, called only where this ready item's whole-area search ran to its end with no legal cell. While fields are listed, the item gets one waiver and the
		/// caller keeps it ready: its next search runs unprotected and decides. False = nothing is listed, or the item had its waiver: the caller goes on to its failure path.
		/// </summary>
		public bool RefSiteProtectWaive(ProductionItem item)
		{
			if (item == null || !RefSiteProtectArmed || Info.RefineryTypes.Contains(item.Item))
				return false;

			var now = world.WorldTick;
			RefSiteRefresh(now);
			if (refSiteProtect.IsEmpty || !refSiteWaivers.TryWaive(item, now))
				return false;

			RefSiteWaiverRow(item, "no_cell");
			return true;
		}

		/// <summary>
		/// The final veto at the issue point, on the actor actually placed. True = do not send the order now (the item stays ready). The third refusal of one item is
		/// its waiver instead (the searches keep offering a cell this shape may not take), so a ready item is never held for good.
		/// </summary>
		public bool RefSiteFinalVeto(ProductionItem item, ActorInfo placed, CPos topLeft)
		{
			if (item == null || Info.RefineryTypes.Contains(item.Item) || !RefSiteProtected(placed, topLeft))
				return false;

			var now = world.WorldTick;
			if (!refSiteWaivers.Strike(item, now) || !refSiteWaivers.TryWaive(item, now))
			{
				RefSiteTouchRow("veto", item, placed, topLeft);
				return true;
			}

			RefSiteWaiverRow(item, "issue_point");
			return false;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefSiteWaiverRow(ProductionItem item, string why)
		{
#if CAMEO_DEV_LOGGING
			if (CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} REF-SITE-PROTECT waiver {item.Item} reason {why} fields {refSiteProtect.Fields} at tick {world.WorldTick}");
			RefSiteRow("waiver", item.Item, null, null, 0, false, why);
#endif
		}

		// MATCH_LOG_ROWS_02 (R23, DEV only): decision rows, topic ref_site. No scan and no world query: the listing is the planner's, read as it stands.
		// keep = the ground kept free per listed field, written when the listing changes; touch = a placement order that was sent onto kept ground (under a waiver, or
		// where the rule let it pass); veto = an order refused at the issue point; waiver = an item let through; refused = the cells the searches were refused since
		// the last such row, at most one row per 250 ticks.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefSiteRow(string phase, string item, ActorInfo placed, CPos? cell, int touch, bool waived, string why)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			var line = BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Int("seat", System.Array.IndexOf(world.Players, player)).Str("topic", "ref_site").Str("phase", phase);
			if (item != null)
				line.Str("item", item);

			if (placed != null)
				line.Str("placed", placed.Name);

			if (cell is { } c)
				line.Int("cell_x", c.X).Int("cell_y", c.Y);

			if (touch > 0)
				line.Str("touched", touch == 1 ? "site" : "rings").Bool("waived", waived);

			if (why != null)
				line.Str("why", why);

			sink.Commit(line);
#endif
		}

		/// <summary>The order just sent stands on kept ground: one row. refSiteTiles holds the placed footprint (the caller filled it).</summary>
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefSiteTouchRow(string phase, ProductionItem item, ActorInfo placed, CPos topLeft)
		{
#if CAMEO_DEV_LOGGING
			var touch = refSiteProtect.Touches(refSiteTiles);
			if (touch > 0)
				RefSiteRow(phase, item.Item, placed, topLeft, touch, refSiteWaivers.Waived(item, world.WorldTick), null);
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefSiteKeepRows(int now)
		{
#if CAMEO_DEV_LOGGING
			var sig = refSiteProtect.Signature();
			var refusedDue = refSiteRefusedSum > 0 && now - refSiteRefusedRowTick >= RefSiteWaivers<ProductionItem>.WaiverTicks;
			if (sig == refSiteKeepSig && !refusedDue)
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			var seat = System.Array.IndexOf(world.Players, player);
			if (sig != refSiteKeepSig)
			{
				refSiteKeepSig = sig;
				var n = refSiteProtect.Fields;
				if (n == 0)
					sink.Commit(BotDecisionLine.Begin("decision", now, "base_builder").Int("seat", seat).Str("topic", "ref_site").Str("phase", "keep").Int("fields", 0));

				for (var i = 0; i < n; i++)
				{
					if (!refSiteProtect.Kept(i, out var rings, out var min, out var max))
						continue;

					var line = BotDecisionLine.Begin("decision", now, "base_builder").Int("seat", seat).Str("topic", "ref_site").Str("phase", "keep")
						.Int("fields", n).Int("slot", i).Str("kept", rings ? "rings" : "site");
					if (!rings)
						line.Str("kept_cells", $"{min.X},{min.Y},{max.X},{max.Y}");

					sink.Commit(line);
				}
			}

			if (refusedDue)
			{
				sink.Commit(BotDecisionLine.Begin("decision", now, "base_builder").Int("seat", seat).Str("topic", "ref_site").Str("phase", "refused")
					.Int("cells", refSiteRefusedSum).Int("since_tick", System.Math.Max(0, refSiteRefusedRowTick)));
				refSiteRefusedSum = 0;
				refSiteRefusedRowTick = now;
			}
#endif
		}

		/// <summary>
		/// Called where a placement order for a ready building is sent, with the actor actually placed: its ground counts as taken at once, so a second order cannot
		/// take the other last site. Ends the item's scope.
		/// </summary>
		public void NoteRefSiteOrder(ProductionItem item, ActorInfo placed, CPos topLeft)
		{
			refSiteAsking = null;
			if (item == null || placed == null || !RefSiteProtectArmed || refSiteProtect.IsEmpty || Info.RefineryTypes.Contains(item.Item) || !RefSiteTiles(placed, topLeft))
				return;

			RefSiteTouchRow("touch", item, placed, topLeft);
			var min = refSiteTiles[0];
			var max = refSiteTiles[0];
			foreach (var t in refSiteTiles)
			{
				min = new CPos(System.Math.Min(min.X, t.X), System.Math.Min(min.Y, t.Y));
				max = new CPos(System.Math.Max(max.X, t.X), System.Math.Max(max.Y, t.Y));
			}

			refSiteProtect.NoteOrder(min, max, world.WorldTick);
		}
	}

	// Row off = build 3: only an active refinery search reserves cells.
	public static partial class AblationIds
	{
		public const string RefSiteProtect01 = "ref_site_protect_01";
	}
}
