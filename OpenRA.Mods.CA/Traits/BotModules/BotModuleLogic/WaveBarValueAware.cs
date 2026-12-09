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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-BLOB-01 F1e E2 (row wave_bar_value_aware; pending/ARMY_BLOB_01_F1E_DESIGN_01.md b04bfea8, Fable PASS C2/C3; S12 E2 delta; S13 T11). Playtest 12-09C: a heavy roster with
	/// more than the WAVE-MIN value never launched because the unit bar (12) counted heads. The unit bar follows the value of the seat's ELIGIBLE combat roster: the units that
	/// would carry the value bar, ceil(value bar / mean eligible unit value), never below the learned floor and never above the seat's own tier unit bar (the bar only drops).
	/// Pure: no game-world access, no RNG, no static state.
	/// </summary>
	public static class WaveBarValueAware
	{
		/// <summary>The learned floor of the dropped unit bar (tools/ai/learnables.yaml rank 102).</summary>
		public const string FloorKnob = "wave.min_units_floor";

		public const int PriorFloor = 6;
		public const int MinFloor = 3;
		public const int MaxFloor = 12;

		/// <summary>
		/// The unit bar for this roster. Returns <paramref name="tierUnits"/> unchanged (no drop) when the tier has no unit bar or no value bar, when the eligible roster is
		/// empty or worthless (no division; the ordinary no-ready path), or when the eligible combat units do NOT carry the value bar on their own (S12: a support unit or any
		/// non-eligible unit bought for its value never makes a wave ready). Otherwise ceil(valueBar x eligibleUnits / eligibleValue) units, at least the learned floor clamped to
		/// the tier bar (C2: a low tier is never raised by the floor), at most the tier bar.
		/// </summary>
		public static int UnitBar(int tierUnits, int valueBar, int eligibleUnits, long eligibleValue, int learnedFloor)
		{
			if (tierUnits <= 0 || valueBar <= 0 || eligibleUnits <= 0 || eligibleValue <= 0 || eligibleValue < valueBar)
				return Math.Max(0, tierUnits);

			// ceil(valueBar / mean) with mean = eligibleValue / eligibleUnits, exact in long. eligibleValue >= valueBar keeps need <= eligibleUnits.
			var need = ((long)valueBar * eligibleUnits + eligibleValue - 1) / eligibleValue;
			var floor = Math.Clamp(learnedFloor, 1, tierUnits);
			return (int)Math.Clamp(need, floor, tierUnits);
		}

		/// <summary>The learned floor's bounds as the knob reader clamps them (registry min 3, max 12); the tier clamp is applied in <see cref="UnitBar"/>.</summary>
		public static int ClampFloor(int learnedFloor) => Math.Clamp(learnedFloor, MinFloor, MaxFloor);
	}

	/// <summary>
	/// S13 T11 / Fable C3: ONE unit bar per wave generation. The generation is the team order (its Seq): the first read after an order opens freezes the bar the launch used,
	/// and every later reader of that order (push bar, bar-timeout push, keep-going, pincer, rejoin, log) gets the same bar, so a blob that launched at 9 heavy units is never
	/// asked for 12 at the push or the timeout. Losses and eligibility changes after the launch change the force, never the requirement. No open order = no generation: the
	/// live bar (the launch question itself). The frozen bar is never above the seat's current tier bar (the bar only drops).
	/// </summary>
	public sealed class WaveBarGeneration
	{
		public const int NoOrder = -1;

		public int Seq { get; private set; } = NoOrder;

		public int Units { get; private set; }

		/// <summary>True when <see cref="Read"/> will take <paramref name="liveUnits"/> for this order: no open order, or a new one. The caller builds the live bar only then.</summary>
		public bool NeedsLive(int orderSeq) => orderSeq < 0 || orderSeq != Seq;

		public int Read(int orderSeq, int liveUnits, int tierUnits)
		{
			if (orderSeq < 0)
				return Math.Min(liveUnits, Math.Max(0, tierUnits));

			if (orderSeq != Seq)
			{
				Seq = orderSeq;
				Units = liveUnits;
			}

			return Math.Min(Units, Math.Max(0, tierUnits));
		}
	}
}
