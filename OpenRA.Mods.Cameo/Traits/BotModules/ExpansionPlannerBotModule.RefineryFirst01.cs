#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// REFINERY-FIRST-01 (row refinery_first_01; the switch lives on the base builder). The planner names the resource fields that our buildings have reached, that hold no friendly
	// refinery, have none on the way there and are safe. It reads the claim order and does not change it: which field the next refinery takes stays the order's answer.
	// A field is a connected resource patch: two demand zones of one patch are one field (USER map 12-22: the start ore is two zones).
	public partial class ExpansionPlannerBotModule
	{
		readonly List<CPos> refineryFirstAnchors = new();

		void RefineryFirstReplan(List<int> order, List<CPos> buildingTiles, int tick)
		{
			var builder = baseBuilders.FirstOrDefault(t => t.IsTraitEnabled());
			if (RefDemandZones && builder != null && builder.RefineryFirstArmed && !MainBuildingOpening)
			{
				var tested = 0;
				foreach (var i in order)
				{
					if (refineryFirstAnchors.Count >= RefineryFirstCA.MaxFields || tested++ >= RefineryFirstCA.MaxTested)
						break;

					var zone = i < anchorFieldIds.Length ? anchorFieldIds[i] : -1;
					if (zone < 0 || zone >= zoneCellsById.Count || !RefineryFirstOpen(i, tick) || RefineryFirstListed(i))
						continue;

					if (FrontierTouchesRefineryZone(buildingTiles, zoneCellsById[zone], Info.ReachCells) && builder.ExpansionRefinerySafe(anchors[i]))
						refineryFirstAnchors.Add(anchors[i]);
				}
			}

			if (builder?.RefFirstServiceArmed == true && !MainBuildingOpening)
				ReplanFirstService(order, builder, tick);

			RefineryFirstReachedRows();
		}

		bool RefineryFirstSameField(int a, int b)
		{
			if (a == b)
				return true;

			var field = ResourceFieldIdForAnchor(a);
			return field >= 0 && field == ResourceFieldIdForAnchor(b);
		}

		bool RefineryFirstListed(int index)
		{
			foreach (var anchor in refineryFirstAnchors)
				if (RefineryFirstSameField(anchors.IndexOf(anchor), index))
					return true;

			return false;
		}

		// No friendly refinery stands in any zone of the field and none is on the way to it (a placed one that has not landed yet).
		bool RefineryFirstOpen(int index, int tick)
		{
			for (var a = 0; a < anchors.Count && a < anchorFieldIds.Length; a++)
				if (RefineryFirstSameField(a, index) && ZoneStandingCount(anchorFieldIds[a]) > 0)
					return false;

			foreach (var (anchor, until) in anchorPendingUntil)
				if (tick < until && anchors.IndexOf(anchor) is var a && a >= 0 && RefineryFirstSameField(a, index))
					return false;

			return true;
		}

		int IBotExpansionTargetProvider.RefineryFirstFields(out CPos anchor)
		{
			anchor = default;
			var open = 0;
			if (!LawActive || !RefDemandZones)
				return 0;

			// Read again at every ask: a field served, claimed or parked since the replan no longer counts.
			var tick = world.WorldTick;
			foreach (var candidate in refineryFirstAnchors)
			{
				var index = anchors.IndexOf(candidate);
				if (index < 0 || !RefineryFirstOpen(index, tick) || AnchorBlockedForClaims(index, tick))
					continue;

				if (open++ == 0)
					anchor = candidate;
			}

			return open;
		}

#if CAMEO_DEV_LOGGING
		readonly HashSet<CPos> refineryFirstReached = new();
#endif

		// DEV only: one row when a field joins the list.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefineryFirstReachedRows()
		{
#if CAMEO_DEV_LOGGING
			refineryFirstReached.RemoveWhere(a => !refineryFirstAnchors.Contains(a));
			foreach (var anchor in refineryFirstAnchors)
				if (refineryFirstReached.Add(anchor))
					RefineryFirstRow("field_reached", anchor, anchor);
#endif
		}

		// DEV only: every placed refinery; first = its field was on the list.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefineryFirstPlacedRow(CPos anchor, CPos site)
		{
#if CAMEO_DEV_LOGGING
			RefineryFirstRow("ref_placed", anchor, site);
#endif
		}

#if CAMEO_DEV_LOGGING
		void RefineryFirstRow(string decision, CPos anchor, CPos site)
		{
			if (!CrawlDecisionLogOn)
				return;

			var index = anchors.IndexOf(anchor);
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId).Int("seat", Seat)
				.Str("topic", "refinery_first").Str("decision", decision).Int("ax", anchor.X).Int("ay", anchor.Y).Int("x", site.X).Int("y", site.Y)
				.Int("zone", index >= 0 && index < anchorFieldIds.Length ? anchorFieldIds[index] : -1).Bool("first", index >= 0 && RefineryFirstListed(index)));
		}
#endif
	}
}
