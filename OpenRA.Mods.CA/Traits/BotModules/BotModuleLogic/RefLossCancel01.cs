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
	// REF-LOSS-CANCEL-01 (USER 12-14 "NO refinery means refinery next, cancel the building in production"; Orchestrator ruling on ECON-STATE-02 item 3; row
	// ref_loss_cancel_01). With no refinery standing and none queued or ready anywhere, a living construction yard and a refinery this queue can build that is
	// not banned for lack of space, the building queue cancels the building in production (one provable same-name entry; never a refinery, a defence or a
	// yard), so S2's refinery takes the next start. Never a READY building, and at most one cancel per producer per lost episode. That refinery also skips the A5 power swap and S1 (power first). This is the ONLY exception to NO-CANCEL-01.
	// Row off = no cancel, A5 and S1 as before.
	public static partial class AblationIds
	{
		public const string RefLossCancel01 = "ref_loss_cancel_01";
	}

	public static class RefLossCancelCA
	{
		/// <summary>The economy has lost its last refinery: none stands, none is queued or ready, a yard lives to rebuild one and a refinery can be placed
		/// (buildable now and not banned for lack of space).</summary>
		public static bool Lost(int standingRefineries, int refineriesInFlight, int standingYards, bool refineryPlaceable) =>
			standingRefineries <= 0 && refineriesInFlight <= 0 && standingYards > 0 && refineryPlaceable;

		/// <summary>Whether the item in production may be cancelled for the refinery: still in production (a READY building waiting for placement frees the
		/// queue as soon as it is placed, so cancelling it would only throw away its build time), not a refinery, defence or yard, and exactly one same-name
		/// entry on the producer's enabled queues (Order.CancelProduction removes the last same-name entry, so only a unique one is the provable item).</summary>
		public static bool MayCancel(bool ready, bool isRefinery, bool isDefence, bool isYard, int sameNameEntries) =>
			!ready && !isRefinery && !isDefence && !isYard && sameNameEntries == 1;

		/// <summary>POWER-FIRST-REFINERY-01 (USER 11-22: power plant, barracks, refinery): the opening's first barracks leads while the barracks-first
		/// policy is open and the player has never owned a refinery. After a loss the refinery leads again.</summary>
		public static bool FirstBarracksLeads(bool openingPolicy, bool refineryEverOwned) => openingPolicy && !refineryEverOwned;

		/// <summary>The first refinery leaves S2 to the opening stage: that stage is open, no refinery and no barracks stands or is queued, and a barracks
		/// can be ordered. If that barracks then fails a start test, the opening offers the refinery next on the same sweep.</summary>
		public static bool HoldsFirstRefinery(bool openingStage, int refineriesWithQueued, bool barracksWithQueued, bool barracksOffered) =>
			openingStage && refineriesWithQueued <= 0 && !barracksWithQueued && barracksOffered;
	}
}
