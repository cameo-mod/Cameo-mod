#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// HARV-EARLY-SLOT-01 (row harv_topup_slot_01). The unit roll tops a serial queue up before its running item ends, so a harvester that needs an empty queue
	// never finds one (the same race as the MCV's, YARD-RECOVERY-01). Order for a top-up slot: MCV, harvester, roll.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateHarvTopUp;
		bool HarvTopUpOn => switchesActive && Info.HarvTopUpSlot && !ablateHarvTopUp.Off(player, AblationIds.HarvTopUpSlot01);

		/// <summary>A serial queue whose running work ends before the next pass, and that got no start this visit (TopUpSlot).</summary>
		bool HarvTopUpFree(ProductionQueue queue) => HarvTopUpOn && queue.Enabled && TopUpSlot(queue);

		/// <summary>
		/// The harvester target first, then a waiting harvester request, each under its own rules (target, over-cap guard, HARV-FIRST-MONEY-01, the yard's cash hold).
		/// Only while no harvester is queued anywhere: a factory then alternates between a harvester and a unit of the roll instead of building harvesters only.
		/// The harvester waits behind the running item, and the engine takes no cash for it until it is the head.
		/// </summary>
		void TryServeHarvesterEarlySlot(IBot bot)
		{
			if (!HarvTopUpOn || !DepthOn || !RefreshHarvesterCounts() || harvestersQueued > 0)
				return;

			if (HarvesterTargetOn && !HarvRequestEventOn)
				ServeHarvesterTarget(bot, true);

			// a start above is counted at once (NotifyStarted -> HarvesterStarted)
			if (harvestersQueued > 0 || !HarvPaygoOn || !buildIntents.HasWaiting || (harvestersLive > 0 && YardCashHold()))
				return;

			foreach (var intent in buildIntents.WaitingSnapshot())
			{
				if (!IsPaygoHarvesterRequest(intent.Name) || (HarvesterTargetOn && HarvesterOverCap(intent.Name)))
					continue;

				if (!TryStartPaygoRequest(bot, intent, true))
					continue;

				HarvEarlyRow(null, intent.Name, "request");
				return;
			}
		}

		// DEV only: one row per early start, to count them against the no_free_slot drops.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvEarlyRow(ProductionQueue queue, string item, string path)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", System.Array.IndexOf(world.Players, player))
				.Str("decision", "harv_early_slot")
				.Str("path", path)
				.Str("item", item)
				.Str("queue", queue?.Info.Type ?? "none")
				.Int("live", harvestersLive)
				.Int("queued", harvestersQueued)
				.Int("target", harvesterTarget)
				.Int("cap", harvesterCap)
				.Int("bank", CashLedger.Bank(playerResources)));
#endif
		}
	}
}
