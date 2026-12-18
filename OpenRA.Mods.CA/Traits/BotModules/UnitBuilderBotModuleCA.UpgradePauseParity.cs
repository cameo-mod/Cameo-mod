#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PROD-FIX-02 C (research 13 R13-02, Orchestrator 12-14 "fix by capability parity, not by queue label"; row upg_pause_parity_01).
	// UpgradeServiceThroughPause names queue labels, and BuildingAddons was missing from it, so a paid building plug was held by every non-cap pause vote
	// while the same paid item on the Upgrades queue advanced. With the row on, the label list is not read: a paid served item is held by a non-cap pause
	// vote only when it produces a mobile unit (the units the vote protects cash for). Row off = the label list (PROD-BUSY-02) as before.
	public static partial class AblationIds
	{
		public const string UpgradePauseParity01 = "upg_pause_parity_01";
	}

	public static class UpgradePauseParityCA
	{
		/// <summary>Whether a non-cap pause vote holds a served item, by what the item is: only a paid item that produces a mobile unit. No queue label.</summary>
		public static bool HeldByPause(bool pauseVoteUp, int cost, bool producesMobileUnit) => pauseVoteUp && cost > 0 && producesMobileUnit;
	}

	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateUpgradePauseParity;
		bool UpgradePauseParityOn => switchesActive && Info.UpgradePauseParity && !ablateUpgradePauseParity.Off(player, AblationIds.UpgradePauseParity01);

		/// <summary>The served item is a mobile unit (Mobile or Aircraft), the kind of start a unit-production pause vote protects cash for.</summary>
		static bool ProducesMobileUnit(ActorInfo item) => item.HasTraitInfo<MobileInfo>() || item.HasTraitInfo<AircraftInfo>();
	}
}
