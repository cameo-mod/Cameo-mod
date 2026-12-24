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
	/// <summary>YARD-RECOVERY-01, pure and world-free: the rules of the MCV rebuild after the last construction yard is gone.</summary>
	public static class YardRecoveryCA
	{
		public const string CancelWaitKnob = "yard.cancel_wait_ticks";
		public const int MinCancelWait = 0;
		public const int MaxCancelWait = 1500;

		/// <summary>Safety exit of the cash hold: ticks since the yard was lost, counted again from the MCV's start; never longer than twice this from the loss.</summary>
		public const int MaxHoldTicks = 1500;

		/// <summary>Safety gap between two cancels of one player, so a refused MCV order cannot empty the factories again and again.</summary>
		public const int CancelGapTicks = 750;

		/// <summary>The MCV goes ahead of the harvesters, except when no harvester lives and the bank does not cover the MCV: then income comes first.</summary>
		public static bool McvFirst(int harvestersLive, int bank, int price) => harvestersLive > 0 || bank >= price;

		/// <summary>Other starts wait while the MCV still needs more cash than the bank holds; it ends after <see cref="MaxHoldTicks"/>, and for good at twice that.</summary>
		public static bool HoldCash(int need, int bank, int heldTicks, int deadTicks) =>
			need > 0 && bank < need && heldTicks < MaxHoldTicks && LossOpen(deadTicks);

		/// <summary>The outer deadline of one loss, for every wait after it: counted once from the loss, never restarted by a visit or by an MCV start.</summary>
		public static bool LossOpen(int deadTicks) => deadTicks < 2 * MaxHoldTicks;

		/// <summary>YARD-LOST-ONE-HARVESTER-01: no yard and no MCV, none of the queues holds one, no start of one is on its way, a queue offers one, and the deadline of the loss
		/// is not over. A factory can offer an MCV it never starts (a blocked head, an empty bank), so the offer alone would never end the wait.</summary>
		public static bool McvOpen(bool yard, int mcvs, bool queued, int ticksSinceStart, int latencyTicks, bool offered, int deadTicks) =>
			!yard && mcvs <= 0 && !queued && ticksSinceStart >= latencyTicks && offered && LossOpen(deadTicks);

		/// <summary>While that MCV is still to be started a harvester starts only as the one harvester of a player who has none, and only for a standing refinery.</summary>
		public static bool HarvesterWaits(bool mcvOpen, int live, int queued, int refineries) => mcvOpen && (live > 0 || queued > 0 || refineries <= 0);

		/// <summary>The running item is worth a cancel: it would block longer than the accepted wait, and bank plus refund cover the MCV.</summary>
		public static bool CancelHead(int headTicks, int waitTicks, long bank, int headPaid, int price) =>
			headTicks > waitTicks && bank + headPaid >= price;
	}
}
