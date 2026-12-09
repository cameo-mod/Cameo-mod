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
	/// ARMY-BLOB-01 F1d (pure, row tl_engage_line). Playtest 12-09B: the army fought a 31-35 unit blob in pieces. The team push is held while the gathered blob
	/// is below the engage line times the enemy the seat OBSERVES at the target (OUTMATCH_01_DESIGN: engage line 1100 + 20 (r + 1) per mille, r = tier rank).
	/// The line is a learned value (registry tl.engage_line_permille) with the tier line as its prior.
	/// </summary>
	public static class TeamLeadEngage
	{
		public const string LineKnob = "tl.engage_line_permille";
		public const int MinLine = 1000;
		public const int MaxLine = 3000;

		/// <summary>Every tier's BotLimits.RoleMixUnnamedTotalPct is 10 + r (ai.yaml DIFFICULTY SCALE); the same rank source and bounds as the F6d contest line (CrawlContest.TierRank).</summary>
		public const int RoleMixTierBase = 10;
		public const int MaxTierRank = 10;

		/// <summary>
		/// The tier's engage line, per mille: 1100 + 20 (r + 1), the same formula as CrawlContest.EngageLinePermille (F6d), so the crawl contest and the team push meet
		/// the enemy at one line. Hard (r 5) = 1220. 0 = the bot has no tier line (no BotLimits or RoleMixUnnamedTotalPct below 10): the rule is then inert.
		/// </summary>
		public static int TierLinePermille(int roleMixUnnamedTotalPct)
		{
			if (roleMixUnnamedTotalPct < RoleMixTierBase)
				return 0;

			var rank = Math.Clamp(roleMixUnnamedTotalPct - RoleMixTierBase, 0, MaxTierRank);
			return Math.Clamp(1100 + 20 * (rank + 1), MinLine, MaxLine);
		}

		/// <summary>
		/// Hold the push: the blob value is below line/1000 of the observed enemy value. Nothing observed (0) never holds; a line of 0 never holds.
		/// </summary>
		public static bool Holds(long blobValue, long observedEnemyValue, int linePermille) =>
			linePermille > 0 && observedEnemyValue > 0 && Math.Max(0, blobValue) * 1000 < observedEnemyValue * linePermille;

		/// <summary>The blob value the line needs against the observed enemy (rounded up), for the decision row.</summary>
		public static long Needed(long observedEnemyValue, int linePermille) =>
			observedEnemyValue <= 0 || linePermille <= 0 ? 0 : (observedEnemyValue * linePermille + 999) / 1000;
	}
}
