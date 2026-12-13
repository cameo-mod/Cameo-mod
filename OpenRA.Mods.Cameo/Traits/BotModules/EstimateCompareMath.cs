#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// E1-c: the pure maths of the DEV row `estimate_compare` (design section 6). Each block sets what a reader uses today (`old`) beside what it would use with the
	/// estimate (`new`). Nothing here is read by a decision.
	/// </summary>
	internal static class EstimateCompareMath
	{
		/// <summary>One regular row per bot every 750 ticks (log budget, as the enemy rows).</summary>
		public const int RegularTicks = 750;

		/// <summary>
		/// Crawl parity with the estimate (base design 2.7): the same ratio x remembered value / estimate. -1 = not computable: no remembered value (the old ratio is
		/// then the "empty enemy" maximum and cannot be scaled), no estimate, or a negative ratio. The product saturates; the result is capped at int.MaxValue.
		/// </summary>
		public static int ParityNew(int oldRatioPct, long remembered, long estimate)
		{
			if (oldRatioPct < 0 || remembered <= 0 || estimate <= 0)
				return -1;

			var scaled = EnemyEstimateFrame.SatMul(oldRatioPct, remembered) / estimate;
			return scaled > int.MaxValue ? int.MaxValue : (int)scaled;
		}

		/// <summary>The crawl gate (e) would decide differently: the planner's own rule on both ratios. A ratio that is not computable never flips.</summary>
		public static bool ParityFlip(int oldRatioPct, int newRatioPct, int floorPct) =>
			newRatioPct >= 0 && ExpansionPlannerBotModule.ArmyParityAdmits(oldRatioPct, floorPct) != ExpansionPlannerBotModule.ArmyParityAdmits(newRatioPct, floorPct);

		/// <summary>The middle cell of two cells.</summary>
		public static CPos Mid(CPos a, CPos b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

		/// <summary>A place reader with the estimate (base design 2.7): max(region threat, UnlocatedAt). Negative inputs count as 0.</summary>
		public static long PlaceNew(long regionThreat, long unlocatedAt) => Math.Max(Math.Max(0, regionThreat), Math.Max(0, unlocatedAt));

		/// <summary>Production per game minute from a rate per tick x 1000. Saturates.</summary>
		public static long RatePerGameMin(long rateMilliPerTick, long ticksPerGameMin) =>
			rateMilliPerTick <= 0 || ticksPerGameMin <= 0 ? 0 : EnemyEstimateFrame.SatMul(rateMilliPerTick, ticksPerGameMin) / 1000;

		/// <summary>A row is due: the first one, 750 ticks after the last one, or when the parity verdict differs from the last row's.</summary>
		public static bool Due(bool written, int lastTick, int tick, bool lastFlip, bool flip) => Regular(written, lastTick, tick) || flip != lastFlip;

		/// <summary>The regular part of Due: only a regular row carries the whole-game counters.</summary>
		public static bool Regular(bool written, int lastTick, int tick) => !written || tick - lastTick >= RegularTicks;
	}
}
