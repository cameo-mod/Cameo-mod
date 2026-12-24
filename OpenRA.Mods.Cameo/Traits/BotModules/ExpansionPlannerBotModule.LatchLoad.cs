#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// LATCH-LOAD-01 (Leader ruling 12-06; Orchestrator recommendation): the ablation latches the decision-log path reads, and the lobby-option cache
// allyBuildEnabled, are resolved once at trait creation (the constructor, right after the owner is known). Before this change their first call came
// from a logger read (DescribeSwitches / DescribeState through the *On properties), so the logging path could initialise them. Resolving here
// changes no value: AblationGate.Off is false in release (no provider), and the DEV answer is a pure function of (owner, id) from the synced lobby
// option. allyBuildEnabled reads MapBuildRadius, whose Created has already run, because the world actor is created before any player actor (World.cs:203).
using System;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		/// <summary>LATCH-LOAD-01: the first call of each latch and of allyBuildEnabled, made at trait creation and never from the logging path.</summary>
		void ResolveLoadTimeAblations()
		{
			_ = ablateCrawlAdvance.Off(player, AblationIds.CrawlAdvanceOnly);
			_ = ablateCrawlSearch.Off(player, AblationIds.CrawlAdvanceSearch);
			_ = ablateMcvDeployFail.Off(player, AblationIds.McvDeployFailPark);
			_ = ablateTeamClaimHalf.Off(player, AblationIds.TeamClaimEnemyHalf);
			_ = ablateCrawlAllyAnchor.Off(player, AblationIds.CrawlAllyAnchor);
			_ = ablateMcvLeaseStall.Off(player, AblationIds.McvLeaseStallRelease);
			_ = ablateExpRefTxn.Off(player, AblationIds.ExpRefTxn);
			_ = ablateExpYardDefence.Off(player, AblationIds.ExpYardDefence);
			_ = ablateExpSiteLadder.Off(player, AblationIds.ExpSiteLadder);
			_ = ablateMainBuildingDropOff.Off(player, AblationIds.MainBuildingDropOff01);
			_ = ablateCrawlLinkNeed.Off(player, AblationIds.CrawlLinkNeed);
			_ = ablateCrawlFrontPace.Off(player, AblationIds.CrawlFrontPace);
			_ = ablateCrawlParityProduction.Off(player, AblationIds.CrawlParityProductionExempt);
			_ = ablateTeamClaims.Off(player, AblationIds.BwmTeamClaims);
			_ = ablateCrawlGoalBoard.Off(player, AblationIds.CrawlGoalClaimBoard);
			_ = ablateFogResourceSites.Off(player, AblationIds.FogResourceSites);
			allyBuildEnabled ??= world.WorldActor.TraitOrDefault<MapBuildRadius>()?.AllyBuildRadiusEnabled ?? false;
		}
	}
}
