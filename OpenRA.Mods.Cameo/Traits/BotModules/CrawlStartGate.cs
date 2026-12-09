#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-REACH-02 slice A (plan CRAWL_MIDDLE_02_PLAN_01, ablation row crawl_placement_anchors). The crawl start gate used to admit a field only within the short range of a
	/// construction YARD, while the engine lets a player place from ANY building that gives buildable area (Building.IsCloseEnoughToBase). With the row on, a field is also admitted
	/// when its distance in link hops from the nearest own placement anchor (the frontier, <c>FieldScore.Hops</c>) is at most the learned StartHops. Pure and world-free, for the tests:
	/// the planner passes in what it already holds, so the gate costs O(1) per field and allocates nothing.
	/// </summary>
	public static class CrawlStartGate
	{
		/// <summary>Bounds of the learned StartHops (knob crawl.start_hops). The seed is McvMinHops - 1, the same window the yard rule had, but measured from the frontier.</summary>
		public const int MinStartHops = 1;
		public const int MaxStartHops = 4;

		/// <summary>The learned knob's registry name (tools/ai/learnables.yaml).</summary>
		public const string StartHopsKnob = "crawl.start_hops";

		public static int ClampStartHops(int hops) => Math.Clamp(hops, MinStartHops, MaxStartHops);

		/// <summary>
		/// Whether one actor's grant serves the crawl link as a placement anchor, the own-actor half of the engine rule: the grant must be enabled and of an area type the link requires
		/// (<paramref name="grantAreaTypes"/> reads empty while the trait is disabled, as GivesBuildableArea.AreaTypes does), and a grant limited to placements built from the actor itself
		/// serves only when that actor is a construction yard (the producer of the crawl link). <paramref name="linkAreaTypes"/> null = the link has no RequiresBuildableArea: the engine
		/// accepts the placement whatever the grants are, so any enabled grant counts.
		/// </summary>
		public static bool GrantServes(IReadOnlySet<string> grantAreaTypes, bool onlyAllowPlacementFromSelf, bool isConstructionYard, IReadOnlySet<string> linkAreaTypes)
		{
			if (grantAreaTypes == null || grantAreaTypes.Count == 0)
				return false;

			if (onlyAllowPlacementFromSelf && !isConstructionYard)
				return false;

			return linkAreaTypes == null || grantAreaTypes.Overlaps(linkAreaTypes);
		}

		/// <summary>
		/// The lobby build radius half of the engine rule: with the option on and a link that RequiresBaseProvider, a placement must lie in a BaseProvider range, so an anchor outside
		/// every such range does not serve. With the option off (Cameo's default) or a link without the requirement the anchor serves.
		/// </summary>
		public static bool ServesWithBuildRadius(bool buildRadiusEnabled, bool linkRequiresBaseProvider, bool anchorInBaseProviderRange) =>
			!(buildRadiusEnabled && linkRequiresBaseProvider) || anchorInBaseProviderRange;

		/// <summary>Whether a cell lies within the range (in cells, Euclidean, as the engine's BaseProvider range) of any provider. No provider = false.</summary>
		public static bool InBaseProviderRange(CPos cell, IReadOnlyList<(CPos Cell, int RangeCells)> providers)
		{
			for (var i = 0; i < providers.Count; i++)
			{
				var (p, range) = providers[i];
				var d = cell - p;
				if ((long)d.X * d.X + (long)d.Y * d.Y <= (long)range * range)
					return true;
			}

			return false;
		}

		/// <summary>N1 (Fable review R_CRAWL_REACH_02_A_32052C99_01): the filter left no serving grant but the player still owns area-giving buildings. The old anchors stand, so the replan never idles because of the filter.</summary>
		public static bool UseUnfilteredFallback(int servingCount, int unfilteredCount) => servingCount == 0 && unfilteredCount > 0;

		/// <summary>
		/// The start-reach term of the eligibility: the row is on, the field is at most <paramref name="startHops"/> link hops from the frontier, and it is not beyond the crawl cap
		/// (CrawlMaxDistance, still measured from the yards). It is OR-ed onto the yard rule, so the row only ever adds reach: a field the yard rule admitted stays admitted.
		/// </summary>
		public static bool InStartReach(bool rowOn, int hops, int startHops, bool beyondCap) =>
			rowOn && hops <= ClampStartHops(startHops) && !beyondCap;

		/// <summary>The crawl eligibility of a field with the start-reach term folded in. Same shape as <c>CrawlFieldLookahead.Eligible</c>; rowOn false is identical to it.</summary>
		public static bool Eligible(int hops, bool inShortRangeOfYard, bool reservedByMcv, bool rowOn, int startHops, bool beyondCap) =>
			CrawlFieldLookahead.Eligible(hops, inShortRangeOfYard || InStartReach(rowOn, hops, startHops, beyondCap), reservedByMcv);

		/// <summary>The DEV line at the start gate when a target is not eligible: the numbers that decide it, so blocker 1 is measurable from a replay. Pure, for the test.</summary>
		public static string RefusalText(int fieldIndex, CPos center, int distToYard, int distToFrontier, int hops, int startHops, bool rowOn, int valueRank, int fieldCount) =>
			$"CRAWL-START not eligible: field {fieldIndex} at {center}: dist_to_yard {distToYard}, dist_to_frontier {distToFrontier}, hops {hops}, startHops {startHops}, row {(rowOn ? "on" : "off")}, value rank {valueRank}/{fieldCount}";
	}
}
