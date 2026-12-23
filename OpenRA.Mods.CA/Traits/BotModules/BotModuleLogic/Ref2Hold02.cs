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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// REF2-FIRST-HOLD-02 (REF2-LATE-01, build 3 6v6 b19bb1cd; Orchestrator ruling 12-23): the second refinery keeps the money. While the bot has exactly one refinery
	/// (standing or in production), a refinery is buildable and under its max, a field is claimable, a yard stands and the bank is below the refinery price, no other NEW
	/// building start is offered. Never held: a refinery, a power plant, a defence, and the first barracks or vehicle factory (the refinery
	/// economy gate itself waits for the first war factory). The two USER exemptions of REF2-FIRST-01 (11-26) stand and nothing wider: the TECH personality may start a radar
	/// provider, the RUSH personality a 2nd or later production building of a role. Pure decisions, no state. Nothing in flight is cancelled.
	/// Exits: the refinery starts (count 2), no claimable field, the bank reaches the price, the yard is lost, the refinery is not buildable or at its max, and the
	/// ceiling: a hold older than the learned <see cref="CeilingKnob"/> lets the next start through, after which the clock starts again.
	/// </summary>
	public static class Ref2Hold02
	{
		public const string CeilingKnob = "ref2.hold_max_ticks";
		public const int CeilingPrior = 1500;
		public const int CeilingMin = 250;
		public const int CeilingMax = 6000;

		/// <summary>The condition of the hold. Every false input is an exit.</summary>
		public static bool Wanted(bool armed, int refineriesOwnedOrQueued, bool refineryBuildable, bool refineryMaxed, bool fieldClaimable, bool yardStands, int bank, int refineryPrice) =>
			armed && refineriesOwnedOrQueued == 1 && refineryBuildable && !refineryMaxed && fieldClaimable && yardStands && refineryPrice > 0 && bank < refineryPrice;

		/// <summary>Starts the hold never touches.</summary>
		public static bool Exempt(bool isRefinery, bool isPower, bool isDefence, bool firstBarracksOrFactory) =>
			isRefinery || isPower || isDefence || firstBarracksOrFactory;

		/// <summary>The two USER exemptions of REF2-FIRST-01, unchanged: TECH for a radar provider, RUSH for a 2nd or later production building of a role.</summary>
		public static bool PersonalityExempt(bool isRadarProvider, bool isProduction, int roleOwnedOrQueued, string personality) =>
			(isRadarProvider && Is(personality, Ref2First.TechPersonality)) || (isProduction && roleOwnedOrQueued >= 1 && Is(personality, Ref2First.RushPersonality));

		static bool Is(string personality, string name) => string.Equals(personality, name, System.StringComparison.OrdinalIgnoreCase);

		/// <summary>The hold clock: the tick the first start was refused (kept while the condition holds), negative = no hold running.</summary>
		public static int Since(int since, bool wanted, int now) => !wanted ? -1 : since >= 0 ? since : now;

		/// <summary>True = this start is not offered now. Past the ceiling the start passes; <see cref="AfterStart"/> then restarts the clock.</summary>
		public static bool Holds(bool wanted, bool exempt, int since, int now, int ceilingTicks) =>
			wanted && !exempt && since >= 0 && now - since <= ceilingTicks;

		/// <summary>A building start was accepted: a hold past its ceiling has had its one turn, so the clock is cleared and the next refusal starts a new hold.</summary>
		public static int AfterStart(int since, int now, int ceilingTicks) => since >= 0 && now - since > ceilingTicks ? -1 : since;
	}

	public static partial class AblationIds
	{
		// ref2_hold_02 off = only the REF2-FIRST-01 holds (radar, 2nd production, with their personality exemptions and the final stall release), as before.
		public const string Ref2Hold02 = "ref2_hold_02";
	}
}
