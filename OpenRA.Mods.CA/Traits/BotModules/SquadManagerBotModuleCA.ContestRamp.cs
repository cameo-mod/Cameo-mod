#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	// C1 slice 2 (design 02 section 3.1): the contest ramp's six points, each read through the learned-knob seam (TeamLeadRaiderKnob -> IBotLearnedKnobs,
	// the Info prior as the fallback, the learnables.yaml bounds). No code constant is a production value: the priors are the Info fields.
	// No caller yet: the order (slice 3) reads this when ContestOrder is armed.
	public partial class SquadManagerBotModuleCA
	{
		internal bool ContestOrderOn => Info.ContestOrder && !IsTraitDisabled;

		ContestRampCA.Ramp ContestRampKnobs() => new(
			TeamLeadRaiderKnob("contest.t1_ticks", Info.ContestT1Ticks, 1425, 5700),
			TeamLeadRaiderKnob("contest.t2_ticks", Info.ContestT2Ticks, 2250, 9000),
			TeamLeadRaiderKnob("contest.t3_ticks", Info.ContestT3Ticks, 3375, 13500),
			TeamLeadRaiderKnob("contest.u1_units", Info.ContestU1Units, 2, 6),
			TeamLeadRaiderKnob("contest.u2_units", Info.ContestU2Units, 4, 16),
			TeamLeadRaiderKnob("contest.u3_units", Info.ContestU3Units, 12, 40));
	}
}
