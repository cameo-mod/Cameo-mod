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
	/// E4 ONE FIGHT QUOTE (design 02 section 2.8): the enemy at a cell for a fight, and the quote of own value against it. Pure: the caller
	/// reads the inputs (the seen armed value, the merged region threat, the remembered defence, the unlocated pool) and passes them in. It
	/// does not replace EngageQuote's maths; EngageQuote.Enemy stays the seen-or-remembered max, and this adds the remembered defence and the
	/// unlocated share on top of it. Off the flag (FightQuoteOne) no caller reads it.
	/// </summary>
	public static class BotFightQuote
	{
		/// <summary>The learned unlocated share (row est.fight_unlocated_permille, rank 171; prior 500, bounds 0-1000).</summary>
		public const string FightUnlocatedKnob = "est.fight_unlocated_permille";
		public const int FightUnlocatedPrior = 500, MinFightUnlocated = 0, MaxFightUnlocated = 1000;

		/// <summary>The cap of a quote, in permille (the quote never exceeds this; an empty enemy gives the cap for any own value).</summary>
		public const long QuoteCap = 1000000;

		/// <summary>
		/// EnemyAt = max(seen now, merged threat) + remembered defence + unlocated x permille / 1000. Negative inputs count as 0 and the
		/// permille is clamped to 0..1000. Long arithmetic.
		/// </summary>
		public static long EnemyAt(long seenNow, long mergedThreat, long rememberedDefence, long unlocated, int unlocatedPermille)
		{
			var threat = Math.Max(Math.Max(0L, seenNow), Math.Max(0L, mergedThreat));
			var share = Math.Clamp(unlocatedPermille, MinFightUnlocated, MaxFightUnlocated);
			return threat + Math.Max(0L, rememberedDefence) + Math.Max(0L, unlocated) * share / 1000;
		}

		/// <summary>
		/// The quote in permille: own value x 1000 / enemy. An enemy of 0 or less gives the cap for an own value above 0 and 0 otherwise;
		/// the result is capped at QuoteCap.
		/// </summary>
		public static long Quote(long ownValue, long enemyAt)
		{
			if (enemyAt <= 0)
				return ownValue > 0 ? QuoteCap : 0L;

			return Math.Min(QuoteCap, Math.Max(0L, ownValue) * 1000 / enemyAt);
		}
	}
}
