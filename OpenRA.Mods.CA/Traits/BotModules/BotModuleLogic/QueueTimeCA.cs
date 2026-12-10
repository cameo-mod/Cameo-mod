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

using System;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// S20-R1 (Orchestrator S20 triage 2fafbbb1, CONFIRMED engine defect): an unstarted ProductionItem keeps the placeholder RemainingTime = 1 until it reaches
	/// the head of its queue (engine ProductionQueue.cs ProductionItem ctor), so RemainingTime / RemainingTimeActual of a waiting item reads as "1 tick".
	/// The shared reading of an item's build ticks, extracted from UnitBuilderBotModuleCA's PR-2 LoadedBuildTicks. Two readings (Fable 962dfefc F1):
	/// WorkTicks = the work the item still holds (for LOAD SUMS: a queue that ticks one item per tick drains the sum of its items' own work), and
	/// ItemTicks = the item's finish time from now (for the EXP-FOLLOWUP-01 A2 queued-defence walk; includes the sharing of a rotating parallel queue).
	/// </summary>
	public static class QueueTimeCA
	{
		/// <summary>
		/// Fable 962dfefc F1: the work this item still holds, for a load sum (UnitBuilder LoadedBuildTicks). A started item = its own RemainingTimeActual
		/// (low-power scaled, NOT multiplied by a parallel queue's sharing, which would count the same ticks once per type in progress); an unstarted one = its
		/// full build time, low-power scaled.
		/// </summary>
		public static int WorkTicks(ProductionQueue queue, ProductionItem item, bool lowPower)
		{
			if (item.Started)
				return Math.Max(0, item.RemainingTimeActual);

			return LowPowerScaled(queue.GetBuildTime(item.ActorInfo, item.BuildableInfo), lowPower, queue.Info.LowPowerModifier);
		}

		/// <summary>
		/// The finish reading: a started item = the queue's RemainingTimeActual (already low-power scaled, and for a rotating parallel queue scaled by its
		/// sharing); an unstarted one = its full build time from the queue, scaled by the queue's LowPowerModifier while power is low. Not for load sums.
		/// </summary>
		public static int ItemTicks(ProductionQueue queue, ProductionItem item, bool lowPower)
		{
			if (item.Started)
				return Math.Max(0, queue.RemainingTimeActual(item));

			return LowPowerScaled(queue.GetBuildTime(item.ActorInfo, item.BuildableInfo), lowPower, queue.Info.LowPowerModifier);
		}

		/// <summary>Pure: a full build time under low power is scaled by the queue's LowPowerModifier (percent), as the engine scales a started item.</summary>
		public static int LowPowerScaled(int buildTicks, bool lowPower, int lowPowerModifierPct) =>
			Math.Max(0, lowPower ? (int)((long)buildTicks * lowPowerModifierPct / 100) : buildTicks);

		/// <summary>Whether the player's power is low (any state other than Normal), as ProductionItem.RemainingTimeActual tests it.</summary>
		public static bool LowPower(Player player) =>
			player?.PlayerActor.TraitOrDefault<PowerManager>() is PowerManager pm && pm.PowerState != PowerState.Normal;

		/// <summary>
		/// S20-R1: the finish of an item cannot be predicted when it is paused, finished and waiting for placement (which also blocks a serial queue), or
		/// cash-short (the bank does not cover what it still costs). Unknown is never timely.
		/// </summary>
		public static bool FinishUnknown(bool paused, bool done, int remainingCost, int bank) => paused || done || bank < remainingCost;
	}
}
