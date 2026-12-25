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
	// PROD-BUSY-01 (USER P0 11-23: "never stop producing; keep all queues busy at all times"). Pure decisions, one switch each.
	public static class ProdBusyCA
	{
		// Factories served per category per pass: every one (the offer budget clamps to the queue count) while the switch is on,
		// else the old saturation/provider width.
		public static int QueuesPerCategory(bool allFactories, bool saturated, int providerWidth) =>
			allFactories ? int.MaxValue : ProductionSaturationCA.QueuesPerCategory(saturated, providerWidth);

		// Whether the unit sweep ends after this category. Switch on: only when what is left of the bank (net of this pass's
		// orders) is under the production cash floor (the reserve exception). Switch off: the old MaximiseProductionCash break.
		public static bool StopCategorySweep(bool allCategories, bool saturated, long cashAndResources, int maximiseCash,
			long bankLeft, int cashFloor) =>
			allCategories ? bankLeft < cashFloor : ProductionSaturationCA.StopCategorySweep(saturated, cashAndResources, maximiseCash);

		// The bank a base-builder producer sees: net of this sweep's unpaid starts while the switch is on, else the live bank.
		public static int SweepBank(bool allProducers, int cashAndResources, int orderedThisSweep) =>
			allProducers ? cashAndResources - orderedThisSweep : cashAndResources;

		// B6 gate 18 (M8 addendum 07): on the armed path the all-categories cash stop never ends the sweep; the admission gates decide each start.
		public static bool SweepStops(bool b6On, bool allCategories, bool saturated, long cashAndResources, int maximiseCash, long bankLeft, int cashFloor) =>
			!(b6On && allCategories) && StopCategorySweep(allCategories, saturated, cashAndResources, maximiseCash, bankLeft, cashFloor);

		// Whether an earlier start in this base-builder sweep holds the next producer of the same category.
		public static bool QueuedThisSweepBlocks(bool allProducers, bool queuedThisSweep) => queuedThisSweep && !allProducers;

		// Whether the next base-builder sweep comes after the short (active) delay.
		public static bool ShortSweepDelay(bool active, bool idleSweep) => active || idleSweep;

		// PROD-BUSY-03: whether a unit pick whose proportional-share test found nothing retries without the share test.
		public static bool ShareFallback(bool idleCap, bool saturated) => idleCap || saturated;

		// PROD-BUSY-03b: the idle-unit limit: the tier value while the switch is on and the tier sets one (>= 0), else the module's.
		public static int IdleLimit(bool tiered, int tierValue, int moduleValue) => tiered && tierValue >= 0 ? tierValue : moduleValue;

		// PROD-FIX-01 F-A: the production reserve P of a unit order; 0 while the switch is on (a negative value is the unset sentinel and stays closed).
		public static int UnitReserveLine(bool exclUpgrades, int line) => exclUpgrades && line >= 0 ? 0 : line;

		// PROD-FIX-01 F-B: the sweep cursor one step on (the loop pre-increments, so the first category visited moves every pass).
		public static int RotateStart(int index, int length) => length <= 0 ? 0 : (index + 1) % length;

		// UNIT-QUEUE-ROTATION-01: the next position after the last first turn (wrapping) that holds a turn; -1 when none does. The cursor is a list position,
		// so a queue that appears or goes away moves no other queue's turn twice. A last of -1 starts at the head of the list.
		public static int NextTurn(int last, int length, System.Func<int, bool> holds)
		{
			for (var step = 1; step <= length; step++)
			{
				var index = (last + step) % length;
				if (holds(index))
					return index;
			}

			return -1;
		}

		// PROD-FIX-01 F-B: the bank the saturation verdict reads: the bank left after this pass's orders when the switch is on and a batch exists.
		public static long SaturationBank(bool consistent, long liveBank, int? batchBankLeft) =>
			consistent && batchBankLeft.HasValue ? batchBankLeft.Value : liveBank;

		// PROD-FIX-01 F-D: how much an interval timer drops at this visit: the game ticks since the last visit (at least 1), else one per visit.
		public static int IntervalStep(bool elapsed, int lastTick, int nowTick) =>
			elapsed && lastTick >= 0 ? System.Math.Max(1, nowTick - lastTick) : 1;
	}
}
