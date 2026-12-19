#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// PROTECT-LEASH-01 and ARBITER-FEED-01 (design: PROTECT_LEASH_01_DESIGN_FRONTRUNNER_01.md and the Orchestrator's rulings). Every switch defaults to false: the row off is today's code.
	// No number lives here: every factor is a learned knob with a prior and a safety clamp (ProtectLeashCA, ArbiterFeedCA), and the core radius comes from the base's own spread.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("PROTECT-LEASH-01 (row protect_leash): a Protection squad never chases beyond a leash measured from its protected point (the damaged own asset that raised it), capped by the distance " +
			"to the nearest own base building (production, construction yard, refinery; a threatened own field counts as one); the leash is a learned permille of the base's own spread. " +
			"A target beyond it is dropped, not chased, and a squad beyond it with no target inside it walks back. A base under attack inside the core is always fought. Off = the squad chases the nearest visible enemy wherever it goes.")]
		public readonly bool ProtectLeashEnabled = false;

		[Desc("PROTECT-LEASH-01 (row protect_verdict): outside the core, a Protection squad engages only with a learned minimum of units and when its value covers the fog-honest estimate of the enemy at the target " +
			"(seen + remembered army + remembered defences + the unlocated share) at a learned margin. Off = it engages whatever it sees.")]
		public readonly bool ProtectVerdictEnabled = false;

		[Desc("PROTECT-LEASH-01 (row protect_feed): a Protection squad that has had no target for the quiet window keeps only what the known threat at home needs and hands the rest to the idle pool, " +
			"where the arbiter and the wave bars can use them. Off = the whole squad stays until the one release trigger fires.")]
		public readonly bool ProtectFeedEnabled = false;

		[Desc("ARBITER-FEED-01 R1 (row arb_feed_cover; needs DefendArbiter): the own-threat answer goes only when what it can send, with the defence already at the spot, covers the observed attack at a margin that " +
			"decays to a learned floor never below parity. A refusal keeps the units in the pool. Off = the answer takes what the pool has, as before.")]
		public readonly bool ArbFeedCoverEnabled = false;

		[Desc("ARBITER-FEED-01 R2 (row arb_feed_bar_exit; needs the one launcher): the final team wave bar has one owner: the age bar, the time exit, and the value exit that lowers it to the engage line over the " +
			"remembered enemy estimate (never below the join floor). Off = the age bar alone.")]
		public readonly bool ArbFeedBarExitEnabled = false;
	}
}
