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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REFINERY-GAP-01 (USER game 1: released refineries stood far from the ore). A refinery whose site search was released took the first legal cell of the whole area.
	// It now takes a site the refinery gap test admits, and with none in the area the legal site with the smallest gap to a field. It is never refused: with no field
	// known, or no legal site that keeps the spacing and has a usable dock, the whole-area search runs as before. One Lane C step per visit, the same cell budget.
	partial class BaseBuilderQueueManagerCA
	{
		sealed class RefineryGapPass
		{
			public RefineryGapSearch Search;
			public WVec[] Docks;
			public int LastTick;
			public int Restarts;
			public bool Spent;
			public CPos? Served;
		}

		readonly ConditionalWeakTable<ProductionItem, RefineryGapPass> refineryGapPasses = new();

		bool RefineryGapOn(ProductionItem item) =>
			PlaceAnywhere02On && !baseBuilder.IsFragileType(item.Item) && baseBuilder.RefineryLawProvider() != null
			&& !(refineryGapPasses.TryGetValue(item, out var pass) && pass.Spent && world.WorldTick - pass.LastTick <= 600);

		bool RefineryGapServes(ProductionItem item, CPos cell) =>
			refineryGapPasses.TryGetValue(item, out var pass) && pass.Served == cell;

		/// <summary>One bounded visit, only while RefineryGapOn. A cell = place there; null = come back next tick (then the whole-area search, if this one is spent).</summary>
		CPos? RefineryGapStep(ProductionQueue queue, ProductionItem item, ActorInfo actorInfo)
		{
			var law = baseBuilder.RefineryLawProvider();
			var bi = actorInfo.TraitInfo<BuildingInfo>();
#if CAMEO_DEV_LOGGING
			using var bbStep = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.SearchAnywhere);
			placeStepStamp = BbPlaceStepStamp.Now();
			placeAnywhereStepPhase = "refinery_gap";
			placeAnywhereStepRebuiltDomain = false;
			placeAnywhereStepBudget = 0;
			placeAnywhereStepTested = 0;
#endif
			placeAnywhereRan = true;
			NotePlaceAnywhereStep();
			var now = world.WorldTick;
			var pass = refineryGapPasses.GetValue(item, static _ => new RefineryGapPass());
			if (now - pass.LastTick > 600)
			{
				pass.Search = null;
				pass.Restarts = 0;
				pass.Spent = false;
			}

			pass.LastTick = now;
			if (pass.Search == null)
			{
				// The first visit only lists the area; the search starts on the next one.
				var adjacent = actorInfo.TraitInfoOrDefault<RequiresBuildableAreaInfo>()?.Adjacent ?? 2;
				var center = baseBuilder.GetBaseCenterForActor(actorInfo);
				pass.Search = new RefineryGapSearch(PlaceAnywhereProviders()
					.OrderBy(a => (a.Location - center).LengthSquared).ThenBy(a => a.ActorID)
					.Select(a =>
					{
						var dims = a.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
						return PlaceAnywhereCA.CandidateRect(a.Location.X, a.Location.Y, dims.X, dims.Y, bi.Dimensions.X, bi.Dimensions.Y, adjacent);
					})
					.ToArray());
				pass.Docks = actorInfo.TraitInfos<DockHostInfo>().Select(d => d.DockOffset).DefaultIfEmpty(WVec.Zero).ToArray();
#if CAMEO_DEV_LOGGING
				placeAnywhereStepRebuiltDomain = true;
#endif
				return null;
			}

			var valuable = baseBuilder.ResourceMapModule?.Info.ValuableResourceTypes;
			bool Legal(CPos cell) =>
				EngineLegal(cell, actorInfo, bi, queue.Actor)
				&& !baseBuilder.PlacementMasked(item.Item, cell)
				&& SpaceGapOk(actorInfo, bi, cell)
				&& BaseBuilderQueueEvalCA.RefinerySiteLegal(world, player, resourceLayer, actorInfo, bi, queue.Actor, true, pass.Docks, valuable, cell);

			int Tier(CPos cell)
			{
				var tier = law.RefinerySpacingActive ? law.RefinerySiteSpacingTier(cell) : RefineryDemand.SpacingAllowed;
				return tier == RefineryDemand.SpacingAllowed ? 0 : tier == RefineryDemand.SpacingFallbackOnly ? 1 : 2;
			}

			var budget = CrawlGrant();
#if CAMEO_DEV_LOGGING
			var testedBefore = pass.Search.Tested;
#endif
			var outcome = pass.Search.Step(budget, cell => law.RefineryResourceGap(item.Item, cell), Legal, Tier);
			placeAnywhereTestedTotal = pass.Search.Tested;
#if CAMEO_DEV_LOGGING
			placeAnywhereStepBudget = budget;
			placeAnywhereStepTested = pass.Search.Tested - testedBefore;
#endif
			if (outcome == RefineryGapSearch.Outcome.Running)
				return null;

			// The best cell may have been found some ticks ago: it is tested once more before the order.
			if (outcome == RefineryGapSearch.Outcome.Site && pass.Search.Best is CPos site)
			{
				if (Legal(site))
				{
					var serves = RefinerySiteSearchLogic.AdmitSample(law.RefineryResourceGap(item.Item, site));
					pass.Served = serves ? site : null;
					NoteRefineryGapPhase(serves ? "gap_serving" : "gap_smallest");
					return site;
				}

				if (pass.Restarts < PlaceAnywhereCA.MaxProviderRestarts)
				{
					pass.Restarts++;
					pass.Search = null;
					return null;
				}
			}

			pass.Search = null;
			pass.Spent = true;
			return null;
		}

#if CAMEO_DEV_LOGGING
		// DEV only: how the released refinery being placed now got its site (null = not by this search). Written on its Placed row.
		string refineryGapPhase;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void NoteRefineryGapPhase(string phase)
		{
#if CAMEO_DEV_LOGGING
			refineryGapPhase = phase;
#endif
		}
	}
}
