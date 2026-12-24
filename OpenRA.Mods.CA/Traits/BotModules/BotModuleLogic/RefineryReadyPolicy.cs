#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
	// PROTOSS-STALL-FIX-01: what a READY refinery does after the ready watchdog hands it off.
	// Pure decisions, no world state, so the handoff sequence can be tested without a game.
	public enum RefineryReadyAction
	{
		RetryNextSweep,
		WholeAreaSearch,
		PlaceFound,
		CancelRefund,
		HoldVisible,
	}

	public static class RefineryReadyPolicy
	{
		// handoffs counts this handoff (1 = the first). The first `retries` handoffs leave the refinery READY for the
		// normal refinery pass on the next sweep, which holds visibly when no site exists. After that the whole-area
		// search runs. With the whole-area search off there is nothing to prove a cancel, so the hold stays visible.
		public static RefineryReadyAction OnWatchdogHandoff(int handoffs, int retries, bool placeAnywhereOn)
		{
			if (handoffs <= Math.Max(0, retries))
				return RefineryReadyAction.RetryNextSweep;

			return placeAnywhereOn ? RefineryReadyAction.WholeAreaSearch : RefineryReadyAction.HoldVisible;
		}

		// One whole-area result after the retries are spent. A cell places the refinery. A pass that ran to its end with
		// no cell proves there is no legal cell, so the refinery is cancelled and refunded. An incomplete pass keeps
		// searching. The proof is the pass itself, not the PlaceGap row, so it holds when that row is off.
		public static RefineryReadyAction OnWholeAreaResult(bool cellFound, bool passComplete)
		{
			if (cellFound)
				return RefineryReadyAction.PlaceFound;

			return passComplete ? RefineryReadyAction.CancelRefund : RefineryReadyAction.WholeAreaSearch;
		}
	}
}
