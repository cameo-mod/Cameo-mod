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

namespace OpenRA.Mods.CA.Traits
{
	// HARV-SAFE-01 (PT1217_USER_VS_BOT_01 section 7 row 6: 15 of 17 harvesters killed, 25k = 22% of income; Orchestrator scope 12-18 after the USER
	// ruling: harvesters avoid fields under threat, retreat when attacked, and a field's value counts the rebuild cost of the harvesters lost there).
	// A resource field (a resource-map indice) is UNSAFE while an own harvester was attacked there within the danger window, while the threat map reads
	// remembered enemy strength at it (sightings no older than the window), or while the harvesters lost there (rebuild cost, halved every window) are
	// worth at least what the field holds. Every hold decays (window, half-life, threat age) and the field choice falls back to every field when none is
	// safe, so no harvester is stranded for good (decay-or-exit rule). Integers only.
	public static partial class AblationIds
	{
		public const string HarvSafe01 = "harv_safe_01";
	}

	public static class HarvSafeCA
	{
		public const string DangerKnob = "harv.safe_danger_ticks";
		public const int MinDangerTicks = 250;
		public const int MaxDangerTicks = 9000;

		/// <summary>Per own harvester: the shortest gap between two retreat orders (perf/order budget, as the old module-wide 30).</summary>
		public const int RetreatCooldownTicks = 30;

		/// <summary>The lost rebuild value after <paramref name="ageTicks"/>: halved once per <paramref name="halfLifeTicks"/>.</summary>
		public static long DecayedLoss(long loss, int ageTicks, int halfLifeTicks)
		{
			if (loss <= 0)
				return 0;

			if (halfLifeTicks <= 0 || ageTicks <= 0)
				return loss;

			var shifts = ageTicks / halfLifeTicks;
			return shifts >= 62 ? 0 : loss >> shifts;
		}

		/// <summary>What a field holds: its resource cells at the mean cell value of the map (measured once at load).</summary>
		public static long FieldValue(int resourceCells, int meanCellValue) => Math.Max(0, resourceCells) * (long)Math.Max(0, meanCellValue);

		/// <summary>The field is unsafe for harvesters (see the class note).</summary>
		public static bool Unsafe(bool attackedInWindow, int threat, long decayedLoss, long fieldValue) =>
			attackedInWindow || threat > 0 || (decayedLoss > 0 && decayedLoss >= fieldValue);

		/// <summary>The rebuild cost in the field's attraction: the share of the field's value lost, in resource cells (0 to all the cells).</summary>
		public static int LossCells(long decayedLoss, int resourceCells, long fieldValue)
		{
			if (decayedLoss <= 0 || resourceCells <= 0)
				return 0;

			if (fieldValue <= 0 || decayedLoss >= fieldValue)
				return resourceCells;

			return (int)(decayedLoss * resourceCells / fieldValue);
		}

		/// <summary>The low-effect scan's lack for a field: an unsafe field with own harvesters gives all of them up (they are pushed to a safe field).</summary>
		public static int Lack(int lack, int ownHarvesters, bool unsafeField) => unsafeField && ownHarvesters > 0 ? Math.Min(lack, -ownHarvesters) : lack;

		/// <summary>A stamp is new (the field was not in its danger window): the other harvesters working it are evacuated once.</summary>
		public static bool FreshStamp(bool stamped, int untilTick, int now) => !stamped || untilTick <= now;

		/// <summary>A harvester may get a retreat order now: none yet, or the last one at least <see cref="RetreatCooldownTicks"/> ago.</summary>
		public static bool RetreatDue(bool ordered, int lastTick, int now) => !ordered || now - lastTick >= RetreatCooldownTicks;

		// HARV-LOSS-01 (row harv_rebuy_hold_01, rank 406): the learned window of the truck rebuy hold after a truck loss.
		public const string RebuyKnob = "harv.rebuy_hold_ticks";
		public const int RebuyPrior = 900, MinRebuyHold = 60, MaxRebuyHold = 4000;

		/// <summary>The rebuy hold is on: inside its window, live trucks remain, and no field on the map is safe. Every hold decays (the window) and exits (no trucks, a safe field).</summary>
		public static bool RebuyHoldActive(int holdUntil, int now, int liveTrucks, bool anySafeField) =>
			now < holdUntil && liveTrucks > 0 && !anySafeField;

		/// <summary>The truck target while the hold is on: no replacement beyond the live count.</summary>
		public static int RebuyHoldCap(int target, int liveTrucks) => Math.Min(target, Math.Max(0, liveTrucks));

		// HARV-DOCK-QUEUE-01 (row harv_dock_queue_retreat, rank 419): the learned patience of a truck that is at its dock under fire.
		public const string DockPatienceKnob = "harv.dock_patience_ticks";
		public const int DockPatiencePrior = 300, MinDockPatience = 60, MaxDockPatience = 1200;

		/// <summary>A harvester's refusal episode ends after this many ticks without a refused hit (one log row per episode, not per hit).</summary>
		public const int EpisodeGapTicks = 200;

		/// <summary>
		/// The dock-reserved exemption: a reserved truck stays where it is only while it is at its dock (docking, unloading, or next in line within the
		/// near radius) and has held the reservation under fire for at most the patience. A truck merely queued in a reservation retreats.
		/// </summary>
		public static bool DockExempt(bool atDock, int reservedAgeTicks, int patienceTicks) => atDock && reservedAgeTicks <= patienceTicks;

		/// <summary>A refused or retreating hit starts a new episode when the truck has no open one or the last hit is older than the gap.</summary>
		public static bool NewEpisode(bool open, int lastTick, int now) => !open || now - lastTick > EpisodeGapTicks;
	}
}
