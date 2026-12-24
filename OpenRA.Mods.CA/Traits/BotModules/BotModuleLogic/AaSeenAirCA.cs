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
	/// AA-SEEN-AIR-01 (row aa_seen_air_01): how many anti-air defences AA-FIRST-01 offers first, from the enemy air value the bot has seen. Pure.
	/// The bot wants its own anti-air defence value to be a learned share of the seen enemy air value; the count is that value over the cost of the cheapest
	/// anti-air defence it can build now. Never below the AA-FIRST-01 need, never above the safety cap. No aircraft seen, or a share of 0, is AA-FIRST-01 alone.
	/// </summary>
	public static class AaSeenAirCA
	{
		/// <summary>Learned knob: own anti-air defence value wanted, in percent of the remembered enemy air value.</summary>
		public const string GainKnob = "aa.seen_air_gain_pct";
		public const int PriorGain = 25;
		public const int MinGain = 0;
		public const int MaxGain = 400;

		/// <summary>Safety cap of the count this rule can ask for. The defence stage's own caps still apply below it.</summary>
		public const int MaxNeed = 12;

		/// <summary>Budget: the remembered enemy army is summed at most this often.</summary>
		public const int RefreshTicks = 100;

		public static int Need(int baseNeed, long seenAirValue, int gainPct, int unitCost)
		{
			if (seenAirValue <= 0 || gainPct <= 0 || unitCost <= 0)
				return baseNeed;

			// Rounded up: any seen air value asks for at least one.
			var wanted = (seenAirValue * gainPct + 100L * unitCost - 1) / (100L * unitCost);
			return (int)Math.Max(baseNeed, Math.Min(MaxNeed, wanted));
		}

		/// <summary>
		/// How much of the wanted count may pass the doctrine hold (USER: upgrades and doctrines are necessary): twice the AA-FIRST-01 number, read from that
		/// setting. The rest is still wanted and is offered again when the doctrine is bought or the hold ends (it ends by itself after twice the build time).
		/// </summary>
		public static int PastHold(int baseNeed, int wanted) => Math.Min(wanted, 2 * baseNeed);
	}
}
