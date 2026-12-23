#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// BWM step 5 slice 7 (row bwm_team_claims, neutral). The planner is the first member that may use the team's keyed claim board (crawlplan:<fieldId>, CRAWL D7); the board and its rule are
	// TeamClaimBoard / ClaimTable. This slice moves no consumer: TeamExpandClaim stays what the crawl goal claim reads until the D7 row moves it.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateTeamClaims;

		TeamClaimBoard teamClaims;

		bool TeamClaimsOn => Info.UseTeamClaimBoard && !ablateTeamClaims.Off(player, AblationIds.BwmTeamClaims);

		/// <summary>
		/// The team's claim board with this member armed, or null with the row off (the caller keeps the old path). Resolved at first use, not at trait creation: the team key reads the allied
		/// players, which all exist by then. One lookup after the first call.
		/// </summary>
		internal TeamClaimBoard TeamClaims()
		{
			if (!TeamClaimsOn)
				return null;

			if (teamClaims == null)
			{
				teamClaims = TeamBrain.For(world, player).Board<TeamClaimBoard>();
				teamClaims.Arm(player);
			}

			return teamClaims;
		}
	}
}
