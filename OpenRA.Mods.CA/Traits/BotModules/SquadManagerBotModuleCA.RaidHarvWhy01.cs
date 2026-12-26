#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
#endif
using System.Diagnostics;
#if CAMEO_DEV_LOGGING
using OpenRA.Mods.Common.Traits;
#endif

namespace OpenRA.Mods.CA.Traits
{
	// RAID-HARV-WHY-01 (Orchestrator 12-25): game 94f45d9c had 166 harvester raid picks and no raid: 58 "known, no candidate" and 33 route holds, and the
	// row did not say why. This names the reason behind each of the two counts, in the same raid_harv_gate row. DEV only and log only: the methods are
	// compiled away in the release build (Conditional), nothing the bot reads is written, and no decision changes.
	public partial class SquadManagerBotModuleCA
	{
#if CAMEO_DEV_LOGGING
		// The texts RaidRoutePlan.Hold is set to in RaidRoutePlanFor, in the order of the row keys. Any other text counts as hold_other.
		static readonly string[] HarvRaidHoldTexts =
		{
			"no mobile mover", "target not explored", "search budget", "no explored lane", "route not explored", "risk at waypoint", "risk on route", "no speed on route"
		};

		static readonly string[] HarvRaidWhyKeys =
		{
			"hold_no_mobile_mover", "hold_target_not_explored", "hold_search_budget", "hold_no_explored_lane", "hold_route_not_explored", "hold_risk_at_waypoint",
			"hold_risk_on_route", "hold_no_speed_on_route", "hold_other",
			"nc_not_seen_now", "nc_owner_unknown", "nc_owner_changed", "nc_other_type"
		};

		const int HarvRaidWhyHoldOther = 8;
		const int HarvRaidWhyNotSeen = 9;
		const int HarvRaidWhyOwnerUnknown = 10;
		const int HarvRaidWhyOwnerChanged = 11;
		const int HarvRaidWhyOtherType = 12;

		readonly int[] harvRaidWhyCounts = new int[HarvRaidWhyKeys.Length];

		// One bit per "no candidate" reason seen among the records of the current pick.
		int harvRaidWhySeen;
#endif

		/// <summary>The route hold of this pick, by its reason. Called beside the route_hold count; null = no hold.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void HarvRaidWhyHold(string hold)
		{
#if CAMEO_DEV_LOGGING
			if (hold == null || !DecisionLogOn || !RaidHarvOn)
				return;

			var at = Array.IndexOf(HarvRaidHoldTexts, hold);
			harvRaidWhyCounts[at < 0 ? HarvRaidWhyHoldOther : at]++;
			harvRaidGateChanged = true;
#endif
		}

		/// <summary>Called by the candidate pass for each harvester or refinery record, with what the record resolved to: notes why it would not be taken. The tests are those of the pass, in its order.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void HarvRaidWhyRecord(Actor actor, in BotObservedEnemy seen)
		{
#if CAMEO_DEV_LOGGING
			if (actor == null)
				harvRaidWhySeen |= 1 << 0;
			else if (seen.Owner == null)
				harvRaidWhySeen |= 1 << 1;
			else if (actor.Owner != seen.Owner)
				harvRaidWhySeen |= 1 << 2;
			else if (!RaidHarvObservation.Matches(seen.Harvester, seen.Refinery, actor.Info.HasTraitInfo<HarvesterInfo>(), actor.Info.HasTraitInfo<RefineryInfo>()))
				harvRaidWhySeen |= 1 << 3;
#endif
		}

		/// <summary>After the candidate search of a pick. With no candidate on the visible-pick path, each reason seen among its records counts once; the notes are cleared either way.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void HarvRaidWhyNoCandidate(bool none)
		{
#if CAMEO_DEV_LOGGING
			var seen = harvRaidWhySeen;
			harvRaidWhySeen = 0;
			if (!none || seen == 0 || !DecisionLogOn || !RaidHarvOn)
				return;

			for (var i = 0; i < 4; i++)
				if ((seen & (1 << i)) != 0)
					harvRaidWhyCounts[HarvRaidWhyNotSeen + i]++;

			harvRaidGateChanged = true;
#endif
		}

#if CAMEO_DEV_LOGGING
		void HarvRaidWhyFields(BotDecisionLine line)
		{
			for (var i = 0; i < HarvRaidWhyKeys.Length; i++)
				line.Int(HarvRaidWhyKeys[i], harvRaidWhyCounts[i]);
		}
#endif
	}
}
