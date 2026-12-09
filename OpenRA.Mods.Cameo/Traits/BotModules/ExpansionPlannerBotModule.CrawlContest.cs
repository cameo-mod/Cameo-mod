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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-LEARN-01 F6d CONTEST THE MIDDLE (ablation row crawl_contest; Orchestrator ruling on Fable N1, F6 review): see CrawlContest. The observed enemy presence on a field (F6b) is threat only while the bot's own army is
	// below the engage line over the strength it observes there ("yield"). At or above the line ("contest") the presence does not mark the field down, so it stays a crawl candidate, and the field is published through
	// IBotContestTargetProvider with the cells of the enemy refinery and harvesters seen on it, for the army to kill. The own strength is the value of the own armed mobile units (the planner's own list, nothing observed
	// of the enemy); the enemy strength is the merged observed reading (remembered region threat, F6b presence). The row never orders a unit and never reads an enemy's trait, condition or internal state.
	public partial class ExpansionPlannerBotModule : IBotContestTargetProvider
	{
		AblationLatch ablateCrawlContest;
		bool CrawlContestOn => Info.CrawlContest && CrawlPresenceOn && !ablateCrawlContest.Off(player, AblationIds.CrawlContest);

		long crawlContestOwnStrength;
		int crawlContestEnemy;
		readonly List<BotContestTarget> crawlContestTargets = new();
		int crawlContestPassTick = int.MinValue;

		const int CrawlContestLineRefreshTicks = 250;
		int crawlContestLineTick = int.MinValue;
		int crawlContestLine;

		// The engage line (knob crawl.contest_line_permille, bounds 1000..3000): refreshed at most every 250 ticks. Prior: Info.CrawlContestLinePermille when positive, else the tier formula 1100 + 20 (r + 1), r from the
		// bot's own BotLimits line. This is the one place a learned engage line of the army (ARMY-BLOB F1d) replaces the prior once that seam is on master.
		int CrawlContestLineLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (crawlContestLineTick == int.MinValue || tick - crawlContestLineTick >= CrawlContestLineRefreshTicks || tick < crawlContestLineTick)
				{
					crawlContestLineTick = tick;
					var rank = CrawlContest.TierRank(BotLimitsResolver.Current(player)?.Info.RoleMixUnnamedTotalPct ?? -1, Info.CrawlContestFallbackRank);
					crawlContestLine = RefineryLearn.Resolve(RefineryKnobs, CrawlContest.LineKnob, CrawlContest.PriorLinePermille(Info.CrawlContestLinePermille, rank),
						CrawlContest.MinLinePermille, CrawlContest.MaxLinePermille);
				}

				return crawlContestLine;
			}
		}

		// Once per scoring pass, with the observation: the own army value (the planner's own armed mobile units) and a fresh target list. Row off: nothing is kept, so nothing is published.
		void BeginCrawlContest(List<(CPos Cell, int Value)> ownArmed)
		{
			crawlContestTargets.Clear();
			crawlContestOwnStrength = 0;
			if (!CrawlContestOn)
				return;

			long sum = 0;
			for (var i = 0; i < ownArmed.Count; i++)
				sum += Math.Max(0, ownArmed[i].Value);

			crawlContestOwnStrength = sum;
			crawlContestPassTick = world.WorldTick;
		}

		// The presence the field's threat counts: all of it (yield) or none of it (contest). A contested field is published. mode is the decision row's value. The presence passed in is the WEIGHTED one (F6b's learned
		// weight scales the yield threat); the verdict reads the observed sum UNSCALED (CrawlContest.ObservedAt), so the army's contest does not move with that weight.
		int CrawlContestGate(int fieldIndex, CPos center, int providerThreat, int presence, out string mode)
		{
			mode = CrawlContest.Yield;
			crawlContestEnemy = 0;
			if (!CrawlContestOn)
				return presence;

			var observed = CrawlContest.ObservedAt(center, Info.ClaimRadiusCells, crawlPresenceSightings);
			if (observed <= 0)
			{
				mode = CrawlContest.None; // no observation on the field: no verdict was formed (CRAWL-FIX-C6 C5, a label only)
				return presence;
			}

			var enemy = CrawlContest.EnemyStrength(providerThreat, observed);
			crawlContestEnemy = enemy;
			var line = CrawlContestLineLearned;
			var contest = CrawlContest.Outmatches(crawlContestOwnStrength, enemy, line);
			mode = CrawlContest.Mode(contest);
			if (contest)
				crawlContestTargets.Add(new BotContestTarget(fieldIndex, center, CrawlContest.CellsWithin(center, Info.ClaimRadiusCells, crawlPresenceSightings), enemy,
					(int)Math.Min(int.MaxValue, crawlContestOwnStrength), line, world.WorldTick));

			return CrawlContest.CountedPresence(presence, contest);
		}

		// The state the decision row logs next to the presence: the strengths and the line the verdict used.
		int CrawlContestOwnForLog => (int)Math.Min(int.MaxValue, crawlContestOwnStrength);

		int CrawlContestEnemyForLog => crawlContestEnemy;

		int CrawlContestLineForLog => crawlContestLineTick == int.MinValue ? 0 : crawlContestLine;

		IReadOnlyList<BotContestTarget> IBotContestTargetProvider.ContestTargets =>
			IsTraitDisabled || !CrawlContestOn || crawlContestTargets.Count == 0 || !CrawlContest.Fresh(crawlContestPassTick, world.WorldTick, Info.ReplanTicks)
				? Array.Empty<BotContestTarget>()
				: crawlContestTargets;
	}
}
