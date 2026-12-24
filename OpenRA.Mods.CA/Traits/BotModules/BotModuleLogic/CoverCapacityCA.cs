#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class CoverCapacityCA
	{
		public static long Ceiling(int normal, int gaps) => normal < 0 ? normal : (long)normal + Math.Max(0, gaps);

		public static bool Extra(int normal, int count, int gaps, long buildings, long committed, int price, int share) =>
			normal >= 0 && count >= normal && count < Ceiling(normal, gaps) && buildings > 0 && price > 0
			&& committed + price <= buildings * Math.Clamp(share, 10, 60) / 100;

		public static bool Current(int since, int now, uint expected, uint actual) =>
			expected == actual && now >= since && now - since < 750;

		public static int Priority(int hot, bool repeat, int distanceSquared) =>
			(hot * 2 + (repeat ? 0 : 1)) * 1000000 + Math.Clamp(distanceSquared, 1, 999999);
	}

	partial class BaseBuilderQueueManagerCA
	{
		ActorInfo coverRelief;

		int CoverGaps(string name, out uint asset)
		{
			asset = 0;
			if (!baseBuilder.CoverCapOn)
				return 0;

			var law = baseBuilder.RefineryLawProvider();
			// A colony serving as a paid crawl link remains on the link path.
			return law is IBotFrontDefenseObjectiveProvider cover && name != law.WantedLinkBuilding
				? cover.UncoveredFor(name, out asset) : 0;
		}

		string CoverOfferAtCap() =>
			baseBuilder.CoverCapOn && ExtraDefenceOn && baseBuilder.Info.BuildingFractions != null
				&& baseBuilder.Info.DefenseQueues.Contains(Category) && !baseBuilder.TierFinishHolds()
				&& baseBuilder.RefineryLawProvider()?.WantedFrontDefence is string requested
				&& CoverGaps(requested, out _) > 0 && !NoSpaceBanned(requested) && !PlannerTypeInFlight(requested)
				? requested : null;

		bool CoverCapAdmits(ActorInfo info)
		{
			var gaps = CoverGaps(info.Name, out _);
			return gaps > 0 && CoverBudgetAllows(info, gaps);
		}

		ActorInfo CurrentCoverWait()
		{
			var waiting = baseBuilder.WaitingCoverLoad;
			if (waiting == null)
				return null;
			if (CoverGaps(waiting.Name, out var asset) > 0 &&
				CoverCapacityCA.Current(baseBuilder.WaitingCoverTick, world.WorldTick, baseBuilder.WaitingCoverAsset, asset)
				&& !PlannerTypeInFlight(waiting.Name))
				return waiting;

			baseBuilder.WaitingCoverLoad = null;
			return null;
		}

		bool CoverBudgetAllows(ActorInfo offer, int gaps)
		{
			long buildings = 0;
			long committed = 0;
			foreach (var pair in pipelineOwned)
				if (world.Map.Rules.Actors.TryGetValue(pair.Key, out var standing))
				{
					var value = (long)Math.Max(0, ValuedCost(standing)) * pair.Value;
					buildings += value;
					if (IsArmedDefenceInfo(standing))
						committed += value;
				}

			foreach (var pair in baseBuilder.BuildingsBeingProduced)
				if (world.Map.Rules.Actors.TryGetValue(pair.Key, out var queued) && IsArmedDefenceInfo(queued))
					committed += (long)Math.Max(0, ValuedCost(queued)) * pair.Value;

			var count = PipelineArmedDefenceCount();
			var normal = PipelineDefenceCap();
			if (count >= CoverCapacityCA.Ceiling(normal, gaps) || buildings <= 0 || ValuedCost(offer) <= 0)
				return false;

			var share = RefineryLearn.Resolve(CrawlKnobs(), "bb.defence_cover_share_pct", 35, 10, 60);
			return CoverCapacityCA.Extra(normal, count, gaps, buildings, committed, ValuedCost(offer), share);
		}
	}
}
