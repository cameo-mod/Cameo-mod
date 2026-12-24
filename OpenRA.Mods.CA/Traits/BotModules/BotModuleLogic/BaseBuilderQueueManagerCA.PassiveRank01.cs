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
	// PASSIVE-RANK-01 (row passive_rank_01): in Surplus every served unit queue is busy and the bank rises, so the limit is build capacity and more income only raises
	// the bank. The passive-income stage then waits behind the production cycle: a feasible S8 candidate wins the sweep, and with none (S8 closed, exhausted or every
	// type infeasible) the walk reaches S6 in the same sweep, so passive income is never refused. Power (S1), the expansion refinery and the planner wants (S2), the
	// opening, anti-rush and first copies (S3-S5) keep their place, and so does the refinery per field (S7) against S8. Only the order changes: no hold, no reserve.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablatePassiveRank;

		bool PassiveRankOn => EconStateOn && baseBuilder.PassiveRankArmed && !ablatePassiveRank.Off(player, AblationIds.PassiveRank01);

		/// <summary>Whether S6 is walked behind S8 on this sweep: the row on and the economy state Surplus. Read after EconGrowthOpen() has sampled the machine.</summary>
		bool PassiveRankWaits() => PassiveRankOn && EconStateCA.GrowthOpen(baseBuilder.EconMachine.Current.State);
	}
}
