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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// S11 ENGAGE-QUOTE (pending/S11_ENGAGE_QUOTE_DESIGN_01.md 164e6f17, Fable PASS R_S11_ENGAGE_QUOTE_DESIGN_01_164E6F17_01): ONE pure helper for "own strength that can reach
	/// the objective vs the enemy observed there, at one line", used by the team blob (F1d, row tl_engage_line) and, after Frontrunner's own commit, the crawl contest (F6d).
	/// It lives in Mods.CA so both assemblies reach it. No state, no game-world access, no RNG. The line is ONE learned knob, <see cref="LineKnob"/>, with the tier line as its prior.
	/// </summary>
	public static class EngageQuote
	{
		/// <summary>The one engage-line knob (tools/ai/learnables.yaml rank 101). It replaces tl.engage_line_permille (rank 99, superseded, seeded per scope by tools/ai/fit_learn_all.py).</summary>
		public const string LineKnob = "army.engage_line_permille";

		public const int MinLine = 1000;
		public const int MaxLine = 3000;

		/// <summary>Every tier's BotLimits.RoleMixUnnamedTotalPct is 10 + r (ai.yaml DIFFICULTY SCALE), the one place the ladder rank is written on the bot.</summary>
		public const int RoleMixTierBase = 10;

		public const int MaxTierRank = 10;

		/// <summary>
		/// The tier line, per mille: 1100 + 20 (r + 1) (OUTMATCH engagement commit; Hard r 5 = 1220), clamped to 1000..3000. A bot without a tier line (RoleMixUnnamedTotalPct
		/// below 10) takes <paramref name="fallbackRank"/>; a negative fallback (the default, the F1d rule) = 0 = inert. F6d passes its Info fallback rank.
		/// </summary>
		public static int TierLinePermille(int roleMixUnnamedTotalPct, int fallbackRank = -1)
		{
			int rank;
			if (roleMixUnnamedTotalPct >= RoleMixTierBase)
				rank = roleMixUnnamedTotalPct - RoleMixTierBase;
			else if (fallbackRank >= 0)
				rank = fallbackRank;
			else
				return 0;

			return Math.Clamp(1100 + 20 * (Math.Clamp(rank, 0, MaxTierRank) + 1), MinLine, MaxLine);
		}

		/// <summary>The observed enemy at the objective: the larger of the two fog-honest readings (seen now, remembered), never their sum (they see the same enemy). Negatives count as 0.</summary>
		public static long Enemy(long seenNow, long remembered) => Math.Max(Math.Max(0, seenNow), Math.Max(0, remembered));

		/// <summary>Own strength that can reach the objective: the sum over the own units the CALLER marked reachable (negative values count as 0). Null or empty = 0.</summary>
		public static long Reach(IReadOnlyList<(long Value, bool CanReach)> own)
		{
			if (own == null)
				return 0;

			long sum = 0;
			for (var i = 0; i < own.Count; i++)
				if (own[i].CanReach)
					sum += Math.Max(0, own[i].Value);

			return sum;
		}

		/// <summary>
		/// The verdict: engage while own x 1000 >= enemy x line. Nothing observed (enemy 0 or less) = engage; a line of 0 or less (inert) = engage; a negative own value counts as 0.
		/// Values are long: own x 1000 and enemy x 3000 stay exact for unit-cost sums.
		/// </summary>
		public static bool Engage(long ownReach, long enemy, int linePermille) =>
			linePermille <= 0 || enemy <= 0 || Math.Max(0, ownReach) * 1000 >= enemy * linePermille;

		/// <summary>The own value the line needs against the observed enemy (rounded up), for decision rows. 0 when nothing is observed or the line is inert.</summary>
		public static long Needed(long enemy, int linePermille) =>
			enemy <= 0 || linePermille <= 0 ? 0 : (enemy * linePermille + 999) / 1000;
	}
}
