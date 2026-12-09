#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-LEARN-01 F6d CONTEST THE MIDDLE (Orchestrator ruling on Fable N1 of the F6 review; ablation row crawl_contest). F6b marks a field down once the bot has SEEN the enemy settle it; the USER rule of 12-06 says
	/// "contest the middle". An enemy-settled field therefore counts as threat only while the bot's own army is BELOW the engage line over the enemy strength it observes there (yield). At or above the line the
	/// field keeps its score (contest): it stays a crawl candidate and is published to the army as a target. The line is the OUTMATCH engagement commit, 1100 + 20 (r + 1) per mille with r the difficulty rank (the
	/// ladder's straight line, 0 at noob to 10 at cameogod), read through the learned knob crawl.contest_line_permille. Pure and world-free, for the tests.
	/// </summary>
	public static class CrawlContest
	{
		/// <summary>The learned knob's registry name (tools/ai/learnables.yaml): the engage line, per mille of the observed enemy strength the own army must reach to contest.</summary>
		public const string LineKnob = "crawl.contest_line_permille";

		public const int MinLinePermille = 1000;
		public const int MaxLinePermille = 3000;

		/// <summary>Every tier's BotLimits.RoleMixUnnamedTotalPct is 10 + r (ai.yaml DIFFICULTY SCALE), the one place the ladder rank is written on the bot.</summary>
		public const int RoleMixTierBase = 10;

		public const int MaxTierRank = 10;

		/// <summary>The weight, in per cent, of the observed economy in the CONTEST verdict: always the observed sum itself. The learned presence weight (F6b, crawl.presence_weight_pct) scales only the yield threat; the verdict that
		/// sends the army must not move with it (Code Monkey review of F6d), so it is not a parameter of <see cref="ObservedAt"/> and <see cref="EnemyStrength"/>.</summary>
		public const int ObservedWeightPct = 100;

		public const string Yield = "yield";
		public const string Contest = "contest";

		/// <summary>No enemy is observed on the field: no strength comparison ran and no verdict was formed (the row must not read "yield, enemy 0"). Label only: the counted presence is the same as in yield.</summary>
		public const string None = "none";

		/// <summary>The observed sum on the field for the verdict: the values of the sightings within the claim radius, UNSCALED (no learned weight).</summary>
		public static int ObservedAt(CPos center, int radiusCells, IReadOnlyList<CrawlPresenceSighting> sightings) =>
			CrawlPresence.ThreatAt(center, radiusCells, sightings, ObservedWeightPct);

		/// <summary>The enemy strength the verdict and the published target read: the stronger of the remembered region threat and the unscaled observed sum (never the sum of both).</summary>
		public static int EnemyStrength(int providerThreat, int observed) => CrawlPresence.Merged(providerThreat, observed);

		public static int ClampLinePermille(int permille) => Math.Clamp(permille, MinLinePermille, MaxLinePermille);

		/// <summary>The difficulty rank r (0..10) from the tier's BotLimits.RoleMixUnnamedTotalPct (10 + r); a bot without that line (negative or below the base) takes the fallback rank.</summary>
		public static int TierRank(int roleMixUnnamedTotalPct, int fallbackRank) =>
			roleMixUnnamedTotalPct < RoleMixTierBase
				? Math.Clamp(fallbackRank, 0, MaxTierRank)
				: Math.Clamp(roleMixUnnamedTotalPct - RoleMixTierBase, 0, MaxTierRank);

		/// <summary>The OUTMATCH engagement commit line, 1100 + 20 (r + 1) per mille.</summary>
		public static int EngageLinePermille(int tierRank) => ClampLinePermille(1100 + 20 * (Math.Clamp(tierRank, 0, MaxTierRank) + 1));

		/// <summary>The line the planner uses: the Info override when positive, else the tier formula. The learned knob refines this prior.</summary>
		public static int PriorLinePermille(int infoLinePermille, int tierRank) =>
			infoLinePermille > 0 ? ClampLinePermille(infoLinePermille) : EngageLinePermille(tierRank);

		/// <summary>Whether the own strength reaches the line over the enemy strength: own x 1000 >= enemy x line. No enemy strength is always outmatched; no own strength never outmatches an enemy.</summary>
		public static bool Outmatches(long ownStrength, long enemyStrength, int linePermille)
		{
			if (enemyStrength <= 0)
				return true;

			return Math.Max(0, ownStrength) * 1000 >= enemyStrength * ClampLinePermille(linePermille);
		}

		public static string Mode(bool contest) => contest ? Contest : Yield;

		/// <summary>The presence the field's threat counts: all of it while yielding, none while contesting (the remembered region threat still counts, F6b merged it by the strongest reading).</summary>
		public static int CountedPresence(int presence, bool contest) => contest ? 0 : presence;

		/// <summary>The cells of the observed sightings within <paramref name="radiusCells"/> of the field centre (Euclid), in the order held: the enemy refineries and harvesters on the field, the targets to contest.</summary>
		public static List<CPos> CellsWithin(CPos center, int radiusCells, IReadOnlyList<CrawlPresenceSighting> sightings)
		{
			var cells = new List<CPos>();
			if (sightings == null)
				return cells;

			var radius = Math.Max(0, radiusCells);
			var radiusSq = (long)radius * radius;
			for (var i = 0; i < sightings.Count; i++)
				if (sightings[i].Value > 0 && (long)(sightings[i].Cell - center).LengthSquared <= radiusSq)
					cells.Add(sightings[i].Cell);

			return cells;
		}

		/// <summary>Whether a target published at <paramref name="publishedTick"/> may still be read at <paramref name="nowTick"/>: two re-plan periods, and never from the future.</summary>
		public static bool Fresh(int publishedTick, int nowTick, int replanTicks) =>
			publishedTick != int.MinValue && nowTick >= publishedTick && nowTick - publishedTick <= (long)Math.Max(1, replanTicks) * 2;
	}
}
