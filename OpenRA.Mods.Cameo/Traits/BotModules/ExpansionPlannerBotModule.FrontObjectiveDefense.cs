#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion


using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule : IBotFrontDefenseObjectiveProvider
	{
		const int FrontObjectiveFieldChecks = 4;
		readonly record struct FrontSite(int Field, CPos Cell, Actor Asset, bool Refinery, int Until, bool General = false)
		{
			public FrontDefenseObjective Objective => new(Field, Asset?.ActorID ?? 0, Cell, Refinery);
		}

		Queue<FrontSite> frontRefineries;
		HashSet<int> frontFields;
		FrontSite? frontObjective;
		FrontSite? paidFrontObjective;
		FrontSite? lastFrontObjective;
		ProductionItem releasedFrontDefence;
		readonly HashSet<ProductionItem> heldReleasedFrontDefences = new();
		BuildingInfluence frontBuildingInfluence;

		bool FrontObjectiveOn => Info.FrontObjectiveDefence && LawActive && Info.DriveBaseCrawl && Info.UseCrawlSafety;

		void RememberFrontRefinery(CPos anchor, CPos site, int until)
		{
			if (!FrontObjectiveOn)
				return;

			var field = ResourceFieldIdForAnchor(anchors.IndexOf(anchor));
			if (field < 0 || !(frontFields ??= new HashSet<int>()).Add(field))
				return;

			(frontRefineries ??= new Queue<FrontSite>()).Enqueue(new FrontSite(field, site, null, true, until));
		}

		Actor FrontAssetAt(CPos cell, bool refinery)
		{
			frontBuildingInfluence ??= world.WorldActor.TraitOrDefault<BuildingInfluence>();
			if (frontBuildingInfluence == null)
				return null;

			Actor best = null;
			foreach (var asset in frontBuildingInfluence.GetBuildingsAt(cell))
			{
				if (!FrontAssetLive(asset) || (refinery
					? asset.Location != cell || !asset.Info.HasTraitInfo<RefineryInfo>()
					: !asset.Info.HasTraitInfo<GivesBuildableAreaInfo>()))
					continue;

				if (best == null || asset.ActorID < best.ActorID)
					best = asset;
			}

			return best;
		}

		bool FrontAssetLive(Actor asset) => asset != null && asset.Owner == player && asset.IsInWorld && !asset.IsDead;

		bool FrontObjectiveLive(FrontSite site) => FrontObjectiveOn && FrontAssetLive(site.Asset)
			&& (site.General || site.Refinery || CrawlGoalCommitOn && crawlCommitIndex == site.Field);

		bool FrontObjectiveCovered(FrontSite site) => site.General
			? !coverOpen.Contains(site.Asset.ActorID) : FrontSiteCovered(site.Cell);

		bool FrontSiteCovered(CPos cell)
		{
			foreach (var teammate in world.Players)
			{
				if (teammate != player && !teammate.IsAlliedWith(player))
					continue;

				if (teammate.PlayerActor?.TraitOrDefault<DefenseCoveragePlanner>() is { } planner && planner.HasObjectiveCoverage(cell))
					return true;
			}

			return false;
		}

		FrontSite? NextFrontRefinery()
		{
			var checks = Math.Min(FrontObjectiveFieldChecks, frontRefineries?.Count ?? 0);
			for (var i = 0; i < checks; i++)
			{
				var site = frontRefineries.Dequeue();
				if (site.Asset == null)
				{
					var asset = FrontAssetAt(site.Cell, true);
					if (asset == null)
					{
						if (world.WorldTick < site.Until)
							frontRefineries.Enqueue(site);
						else
							frontFields.Remove(site.Field);
						continue;
					}

					site = site with { Asset = asset };
				}

				if (!FrontAssetLive(site.Asset))
				{
					frontFields.Remove(site.Field);
					continue;
				}

				frontRefineries.Enqueue(site);
				if (!FrontSiteCovered(site.Cell))
					return site;
			}

			return null;
		}

		internal static bool MayOfferFrontObjective(object released, object current, bool held = false) =>
			held || released == null || !ReferenceEquals(released, current);

		static bool IsReadyHead(ProductionItem item) => item.Done && ReferenceEquals(item.Queue.CurrentItem(), item);

		void PruneReleasedFrontDefences()
		{
			if (!FrontObjectiveOn)
			{
				releasedFrontDefence = null;
				heldReleasedFrontDefences.Clear();
				return;
			}

			if (releasedFrontDefence != null && !IsReadyHead(releasedFrontDefence))
				releasedFrontDefence = null;

			heldReleasedFrontDefences.RemoveWhere(static item => !IsReadyHead(item));
		}

		bool MayOfferFrontObjective()
		{
			PruneReleasedFrontDefences();
			return MayOfferFrontObjective(releasedFrontDefence, releasedFrontDefence?.Queue.CurrentItem(),
				releasedFrontDefence != null && heldReleasedFrontDefences.Contains(releasedFrontDefence));
		}

		void IBotFrontDefenseObjectiveProvider.HoldReleasedFrontDefense(ProductionItem item)
		{
			if (!FrontObjectiveOn || !IsReadyHead(item))
				return;

			heldReleasedFrontDefences.Add(item);
			if (ReferenceEquals(releasedFrontDefence, item))
				releasedFrontDefence = null;
		}

		int IBotFrontDefenseObjectiveProvider.HeldReleasedFrontDefenses(string item)
		{
			PruneReleasedFrontDefences();
			var count = 0;
			foreach (var held in heldReleasedFrontDefences)
				if (held.Item == item)
					count++;

			return count;
		}

		void UpdateFrontObjective(ActorInfo defence, IReadOnlyList<CPos> buildingTiles)
		{
			if (!FrontObjectiveOn || !MayOfferFrontObjective()
				|| player.PlayerActor.TraitOrDefault<DefenseCoveragePlanner>() is not IBotDefensePlacementAdvisor { IsActive: true })
				return;

			FrontSite? selected = null;
			if (paidFrontObjective is FrontSite paid)
			{
				if (!FrontObjectiveLive(paid) || FrontObjectiveCovered(paid) || frontDefenceClaim == null)
					paidFrontObjective = null;
				else
					selected = paid;
			}

			FrontSite? buildingGap = null;
			if (selected == null && FrontAssetLive(coverAsset))
			{
				buildingGap = new FrontSite(-1, coverAsset.Location, coverAsset, false, 0, true);
				if (CoverPriority(coverAsset.Location) > 0)
					selected = buildingGap;
			}

			if (selected == null)
				selected = NextFrontRefinery();

			if (selected == null && CrawlGoalCommitOn && crawlCommitIndex >= 0
				&& FrontierAnchor(buildingTiles, crawlTargetEdge) is CPos anchor
				&& FrontAssetAt(anchor, false) is Actor asset && !FrontSiteCovered(anchor))
				selected = new FrontSite(crawlCommitIndex, anchor, asset, false, 0);

			selected ??= buildingGap;

			if (selected != lastFrontObjective)
			{
				if (lastFrontObjective is FrontSite old)
					FrontObjectiveLog(old, !FrontAssetLive(old.Asset) ? "lost"
						: !FrontObjectiveLive(old) ? "retired" : FrontObjectiveCovered(old) ? "covered" : "rotated");
				if (selected is FrontSite next)
					FrontObjectiveLog(next, defence == null ? "no_buildable_defence" : "requested");
				lastFrontObjective = selected;
			}

			if (selected is not FrontSite objective || wantedFrontDefence != null)
				return;

			var item = paidFrontObjective != null ? frontDefenceClaim?.Item : defence?.Name;
			if (item == null || (frontDefenceClaim != null && paidFrontObjective == null))
				return;

			frontObjective = objective;
			wantedFrontDefence = item;
			frontDefenceCell = objective.Cell;
		}

		bool IBotFrontDefenseObjectiveProvider.TryGetFrontDefenseRequest(string item, out FrontDefenseObjective objective)
		{
			objective = default;
			if (!MayOfferFrontObjective() || item != wantedFrontDefence || frontObjective is not FrontSite site || !FrontObjectiveLive(site))
				return false;

			objective = site.Objective;
			return true;
		}

#if CAMEO_DEV_LOGGING
		// The two reads around this one first drop released items that are no longer at the head of their queue. A log line must not do that,
		// or a DEV game could offer an objective earlier than a release game. This one only looks past such an item.
		bool IBotFrontDefenseObjectiveProvider.PeekFrontDefense(string item, out FrontDefenseObjective objective)
		{
			objective = default;
			if (releasedFrontDefence != null && IsReadyHead(releasedFrontDefence) && !heldReleasedFrontDefences.Contains(releasedFrontDefence))
				return false;

			if (item != wantedFrontDefence || frontObjective is not FrontSite site || !FrontObjectiveLive(site))
				return false;

			objective = site.Objective;
			return true;
		}
#endif

		bool IBotFrontDefenseObjectiveProvider.TryGetClaimedFrontDefense(object producer, string item, out FrontDefenseObjective objective)
		{
			objective = default;
			if (!MayOfferFrontObjective() || frontDefenceClaim is not { } claim || !ReferenceEquals(claim.Owner, producer) || claim.Item != item
				|| paidFrontObjective is not FrontSite site || !FrontObjectiveLive(site))
				return false;

			objective = site.Objective;
			return true;
		}

		bool IBotFrontDefenseObjectiveProvider.ReleaseFrontDefensePlacement(object producer, ProductionItem item)
		{
			if (frontDefenceClaim is not { } claim || !ReferenceEquals(claim.Owner, producer)
				|| claim.Item != item.Item || paidFrontObjective == null)
				return false;

			if (frontObjective == paidFrontObjective)
			{
				frontObjective = null;
				wantedFrontDefence = null;
				frontDefenceCell = null;
			}

			releasedFrontDefence = item;
			frontDefenceClaim = null;
			paidFrontObjective = null;
			return true;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void FrontObjectiveLog(FrontSite site, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (CameoTelemetry.Enabled(world))
				Log.Write("debug", $"FRONT-COVER seat={player.ClientIndex} tick={world.WorldTick} field={site.Field} asset={site.Asset?.ActorID} anchor={site.Cell} refinery={site.Refinery} event={reason}");
#endif
		}
	}
}
