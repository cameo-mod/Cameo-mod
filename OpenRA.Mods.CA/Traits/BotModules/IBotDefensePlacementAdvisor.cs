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
	/// <summary>Only crawl fronts and deployed yards are anchored. Organic requests have no site.</summary>
	public enum DefenseSiteKind { CrawlFront, DeployedYard }

	public static class DefenseSiteDispatch
	{
		public static (CPos? Cell, bool Hold) Support(CPos? local, Func<(CPos? Cell, bool Hold)> otherwise) =>
			local.HasValue ? (local, false) : otherwise();
	}

	/// <summary>Optional local search for those two kinds. Off, ablated and Classic return false.</summary>
	public interface IBotSiteDefenseAdvisor
	{
		bool UseLocalSites { get; }
		void OrderedDefense(string item, CPos cell, bool selected);
		CPos? ChooseReleasedDefense(ActorInfo defense, bool antiAir, CPos anchor, Func<CPos, bool> canPlace);
		CPos? ChooseSiteDefense(ActorInfo defense, bool antiAir, DefenseSiteKind kind, CPos anchor, Func<CPos, bool> canPlace, int cursor = 0);
	}

	public readonly record struct FrontDefenseObjective(int Field, uint Asset, CPos Cell, bool Refinery);

	public interface IBotFrontDefenseObjectiveProvider
	{
		int UncoveredFor(string item, out uint asset)
		{
			asset = 0;
			return 0;
		}

		bool TryGetFrontDefenseRequest(string item, out FrontDefenseObjective objective);
		bool TryGetClaimedFrontDefense(object producer, string item, out FrontDefenseObjective objective);
		bool ReleaseFrontDefensePlacement(object producer, ProductionItem item) => false;
		void HoldReleasedFrontDefense(ProductionItem item) { }
		int HeldReleasedFrontDefenses(string item) => 0;

#if CAMEO_DEV_LOGGING
		// TryGetFrontDefenseRequest for a log line: the same answer, but it never changes the planner's state.
		bool PeekFrontDefense(string item, out FrontDefenseObjective objective)
		{
			objective = default;
			return false;
		}
#endif
	}

	public interface IBotFrontDefenseObjectiveAdvisor
	{
		CPos? ChooseCoveringDefense(ActorInfo defense, CPos anchor, Func<CPos, bool> clearsFootprint, Func<CPos, bool> canPlace);
	}

	/// <summary>
	/// Lets a planner choose where the base builder puts a defence. With no ACTIVE advisor the base builder keeps its
	/// own placement (the roll toward the enemy, else a random base cell), draw for draw. Advisors live in
	/// OpenRA.Mods.Cameo and must not be referenced by name here.
	/// </summary>
	public interface IBotDefensePlacementAdvisor
	{
		/// <summary>Whether this advisor is enabled; an inactive advisor is never asked.</summary>
		bool IsActive { get; }

		/// <summary>
		/// The cell for <paramref name="defense"/> (an anti-air defence when <paramref name="antiAir"/>), or null to
		/// leave the choice to the base builder. <paramref name="canPlace"/> applies the base builder's own placement checks.
		/// </summary>
		CPos? ChooseDefenseCell(ActorInfo defense, bool antiAir, CPos baseCenter, Func<CPos, bool> canPlace);
	}
}
