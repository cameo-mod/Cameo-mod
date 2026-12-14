#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	// M8-CASHGATE-01 (USER 12-12, pay-as-you-go: no cash reserve, no saving target, a queue never idles while money exists; census 4dcfe7e9). Three rows of the unit builder, each off in code,
	// armed in the generic yaml block, each with its own ablation id:
	//   paygo_upgrade:          the upgrade gate's cash leg (bank - unpaid - reserve >= full cost) always passes. One paid upgrade at a time and the army floor stay.
	//   paygo_opening_defence:  the opening defence unit starts without its full cost banked. The starting-cash budget is not asked; the cap is a learned number of units
	//                           (knob ub.opening_defence_need, prior OpeningDefenceNeedUnits), so it limits quantity, never money.
	//   paygo_stale_release:    a stale unit hold (refinery pause or pause vote) is released by its age alone; the bank floor StaleHoldSpareCash is not asked.
	public partial class UnitBuilderBotModuleCA
	{
		/// <summary>Safety clamp of the learned opening-defence unit count.</summary>
		public const int OpeningDefenceNeedMax = 12;

		AblationLatch ablatePaygoUpgrade, ablatePaygoOpeningDefence, ablatePaygoStaleRelease;
		bool PaygoUpgradeOn => switchesActive && Info.PaygoUpgrade && !ablatePaygoUpgrade.Off(player, AblationIds.PaygoUpgrade);
		bool PaygoOpeningDefenceOn => switchesActive && Info.PaygoOpeningDefence && !ablatePaygoOpeningDefence.Off(player, AblationIds.PaygoOpeningDefence);
		bool PaygoStaleReleaseOn => switchesActive && Info.PaygoStaleRelease && !ablatePaygoStaleRelease.Off(player, AblationIds.PaygoStaleRelease);

		// The bank the stale-release rule reads: with the row on, a bank no floor can refuse.
		long StaleReleaseBank => PaygoStaleReleaseOn ? long.MaxValue : CashLedger.Bank(playerResources);

		int openingDefenceStarted;
		int openingDefenceNeed = -1;

		// The learned number of opening defence units, read once (the opening is short) through the learned-knob seam; the prior while no provider is armed.
		int OpeningDefenceNeed()
		{
			if (openingDefenceNeed < 0)
				openingDefenceNeed = RefineryLearn.Resolve(player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault(),
					"ub.opening_defence_need", System.Math.Clamp(Info.OpeningDefenceNeedUnits, 0, OpeningDefenceNeedMax), 0, OpeningDefenceNeedMax);

			return openingDefenceNeed;
		}

		/// <summary>The cap of the opening defence under paygo_opening_defence: true while fewer units were started than the learned need. Pure.</summary>
		public static bool OpeningDefenceWanted(int started, int need) => started < need;
	}
}
