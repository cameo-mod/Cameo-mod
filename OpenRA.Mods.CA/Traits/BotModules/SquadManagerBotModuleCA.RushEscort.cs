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

using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		// RUSH-ESCORT-HOLD (restraint row rush_escort_hold). Learned priors are read through
		// RefineryLearn.Resolve; with no provider, or no learned value yet, the Info prior is used.
		public const string RushEscortMaxHoldKnob = "sq.rush_escort_max_hold_ticks";
		public const string RushEscortWaitingKnob = "sq.rush_escort_waiting_permille";
		public const string RushEscortMovingKnob = "sq.rush_escort_moving_permille";
		public const string ConcaveCommitRetryKnob = "sq.concave_commit_retry_ticks";

		AblationLatch ablateRushEscortHold;
		IBotLearnedKnobs rushLearnedKnobs;
		bool rushLearnedKnobsResolved;

		internal bool RushEscortHoldOn => Info.RushEscortHold && !ablateRushEscortHold.Off(Player, AblationIds.RushEscortHold);

		IBotLearnedKnobs RushLearnedKnobs()
		{
			if (!rushLearnedKnobsResolved)
			{
				rushLearnedKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				rushLearnedKnobsResolved = true;
			}

			return rushLearnedKnobs;
		}

		internal int RushEscortHoldMaxTicks => RefineryLearn.Resolve(RushLearnedKnobs(), RushEscortMaxHoldKnob, Info.RushEscortHoldMaxTicks, 100, 1800);
		internal int RushEscortWaitingPermille => RefineryLearn.Resolve(RushLearnedKnobs(), RushEscortWaitingKnob, Info.RushEscortWaitingPermille, 1000, 6000);
		internal int RushEscortMovingPermille => RefineryLearn.Resolve(RushLearnedKnobs(), RushEscortMovingKnob, Info.RushEscortMovingPermille, 1000, 8000);
		internal int ConcaveCommitRetryTicks => RefineryLearn.Resolve(RushLearnedKnobs(), ConcaveCommitRetryKnob, Info.ConcaveCommitRetryTicks, 20, 300);
	}
}
