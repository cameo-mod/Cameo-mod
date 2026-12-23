// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string LostCellLink01 = "lost_cell_link_01";
	}

	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateLostCellLink;
		public bool LostCellLinkOn => Info.LostCellLink && switchesActive && !ablateLostCellLink.Off(player, AblationIds.LostCellLink01);
	}

	partial class BaseBuilderQueueManagerCA
	{
		bool PreferUnlost(ActorInfo actor) =>
			baseBuilder.LostCellLinkOn && !baseBuilder.Info.DefenseTypes.Contains(actor.Name)
			&& !baseBuilder.IsRepairDepot(actor) && !IsRefineryItem(actor.Name)
			&& !actor.HasTraitInfo<AttackBaseInfo>() && !actor.HasTraitInfo<PlugInfo>()
			&& actor.HasTraitInfo<GivesBuildableAreaInfo>() && actor.HasTraitInfo<RequiresBuildableAreaInfo>()
			&& !baseBuilder.IsFragileType(actor.Name);
	}

	public static class LostCellLinkCA
	{
		// Rank 3 is forbidden. Within the allowed tiers preserve the old ordering on each side.
		public static long Merit(long original, bool lost) =>
			lost && original != long.MaxValue ? original | (1L << 55) : original;

		public static bool KeepEarlier(bool enabled, CrawlSiteCA? previous, CrawlSiteCA later) =>
			enabled && later.Lost && previous is { Lost: false };

		public static bool UseKept(CPos? nearest, CPos kept, Func<CPos, bool> legal, Func<CPos, bool> lost) =>
			(!nearest.HasValue || lost(nearest.Value)) && !lost(kept) && legal(kept);

		// No second grant. A legal lost origin remains the answer if this visit has no alternative.
		public static PlaceAnywhereCA.Step Scan(IReadOnlyList<PlaceAnywhereCA.Rect> rects, PlaceAnywhereCA.Cursor cursor,
			int budget, HashSet<CPos> seen, Func<CPos, bool> lost, Func<CPos, bool> legal)
		{
			if (lost == null)
				return PlaceAnywhereCA.Scan(rects, cursor, budget, seen, legal);

			CPos? fallback = null;
			var step = PlaceAnywhereCA.Scan(rects, cursor, budget, seen, cell =>
			{
				if (!legal(cell))
					return false;
				if (!lost(cell))
					return true;

				fallback ??= cell;
				return false;
			});

			return step.Found == null && fallback.HasValue
				? new PlaceAnywhereCA.Step(fallback, step.Tested, false, step.Next) : step;
		}
	}
}
