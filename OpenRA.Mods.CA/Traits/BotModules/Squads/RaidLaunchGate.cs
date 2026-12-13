#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// RL_launch_gate (RCA_NO_WAVE_FRONTRUNNER_01 1674ae9a, section 1.5 item 3; Orchestrator ruling: early guerrilla launches must not spend the first 7-8
	/// units into a flee/die). The pure rules of the guerrilla launch safety gate: integers only, no draw, no world read. The world half is
	/// SquadManagerBotModuleCA.RaidLaunchGate.cs.
	/// <list type="bullet">
	/// <item>Launch only if squadValue >= laneMargin x laneThreat AND squadValue >= armyShare x armyThreat (both in permille).</item>
	/// <item>Unknown passes: a threat of 0 (nothing remembered) never holds its term (the USER wants early pressure).</item>
	/// <item>The margin, the share and the re-form cooldown are learned priors; only the clamps below are fixed safety values.</item>
	/// </list>
	/// </summary>
	public static class RaidLaunchGate
	{
		public const int MinLaneMarginPermille = 250;
		public const int MaxLaneMarginPermille = 4000;
		public const int MinArmySharePermille = 0;
		public const int MaxArmySharePermille = 2000;
		public const int MinCooldownTicks = 150;
		public const int MaxCooldownTicks = 3000;

		public static int ClampLaneMargin(int permille) => Math.Clamp(permille, MinLaneMarginPermille, MaxLaneMarginPermille);

		public static int ClampArmyShare(int permille) => Math.Clamp(permille, MinArmySharePermille, MaxArmySharePermille);

		public static int ClampCooldown(int ticks) => Math.Clamp(ticks, MinCooldownTicks, MaxCooldownTicks);

		/// <summary>One term: unknown (threat 0 or below) passes; otherwise value x 1000 >= threat x permille. The thresholds are clamped by the caller.</summary>
		public static bool Covers(long squadValue, long threat, int permille)
		{
			if (threat <= 0)
				return true;

			return Math.Max(0, squadValue) * 1000 >= threat * Math.Max(0, permille);
		}

		/// <summary>The decision: true = launch, false = hold. Both thresholds are clamped here, so an out-of-range learned value can never widen the gate.</summary>
		public static bool Launch(long squadValue, long laneThreat, long armyThreat, int laneMarginPermille, int armySharePermille)
		{
			return Covers(squadValue, laneThreat, ClampLaneMargin(laneMarginPermille))
				&& Covers(squadValue, armyThreat, ClampArmyShare(armySharePermille));
		}

		/// <summary>
		/// The strongest remembered threat on a densified path, read at every step-th cell and at the last one (the target end). Value-scaled (the largest
		/// region reading), never a sum, so one remembered army read at several samples counts once. Empty path = 0 (unknown).
		/// </summary>
		public static long MaxAlong(IReadOnlyList<(int X, int Y)> dense, int step, Func<int, int, long> threatAt)
		{
			long max = 0;
			if (dense == null || dense.Count == 0)
				return max;

			step = Math.Max(1, step);
			for (var i = 0; i < dense.Count; i += step)
				max = Math.Max(max, threatAt(dense[i].X, dense[i].Y));

			var last = dense[dense.Count - 1];
			return Math.Max(max, threatAt(last.X, last.Y));
		}
	}
}
