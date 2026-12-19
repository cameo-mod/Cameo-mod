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
	/// E4 ONE FIGHT QUOTE (design 02 section 2.8, as corrected by addendum 03): the enemy at a cell for a fight, and the quote of own value
	/// against it. Pure: the caller reads the inputs and passes them in. Every enemy record is a defence or not, so the parts are split:
	/// mobile (army, defences left out) and static (defences only), each the larger of two views of the same things, plus the unlocated
	/// share. A defence is therefore never counted twice. Off the flag (FightQuoteOne) no caller reads it.
	/// E1-d: ScaleAtPlace, the square-law scale of a ratio by the enemy strength at the place, is the one owner of the enemy strength at a place as well.
	/// </summary>
	public static partial class BotFightQuote
	{
		/// <summary>The learned unlocated share (row est.fight_unlocated_permille, rank 171; prior 500, bounds 0-1000).</summary>
		public const string FightUnlocatedKnob = "est.fight_unlocated_permille";
		public const int FightUnlocatedPrior = 500, MinFightUnlocated = 0, MaxFightUnlocated = 1000;

		/// <summary>The cap of a quote, in permille (the quote never exceeds this; an empty enemy gives the cap for any own value).</summary>
		public const long QuoteCap = 1000000;

		/// <summary>
		/// EnemyAt = mobile + static + unlocated x permille / 1000, where
		/// mobile = max(seen mobile now, remembered army of the region) and static = max(seen defences now, remembered defences within the radius).
		/// The caller passes the seen sums split by the defence test and the remembered army (defences left out); the radius is the caller's.
		/// Negative inputs count as 0 and the permille is clamped to 0..1000. Long arithmetic.
		/// </summary>
		public static long EnemyAt(long seenMobile, long rememberedMobile, long seenStatic, long rememberedStatic, long unlocated, int unlocatedPermille)
		{
			var mobile = Math.Max(Math.Max(0L, seenMobile), Math.Max(0L, rememberedMobile));
			var fixedDefence = Math.Max(Math.Max(0L, seenStatic), Math.Max(0L, rememberedStatic));
			var share = Math.Clamp(unlocatedPermille, MinFightUnlocated, MaxFightUnlocated);
			return mobile + fixedDefence + Math.Max(0L, unlocated) * share / 1000;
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

		/// <summary>
		/// E1-d (FOG-PREDICT): the square-law scale of a ratio when the enemy strength at the place exceeds the enemy seen. A force's strength grows with the
		/// square of its size, so a foe side k times larger divides the ratio by k squared, with k = place / seen. Nothing is scaled when nothing is seen or the
		/// place does not exceed the seen: the ratio can only fall.
		/// </summary>
		public static double ScaleAtPlace(double ratio, long seen, long atPlace)
		{
			if (seen <= 0 || atPlace <= seen)
				return ratio;

			var k = (double)atPlace / seen;
			return ratio / (k * k);
		}
	}
}
