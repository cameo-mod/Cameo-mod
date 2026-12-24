#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-FIX-E X1 TEAM PARITY (ablation row crawl_parity_team; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_02 C2, Fable N1/N2 of _03): see CrawlParityTeam. With the row on, the crawl's army-parity gate (e)
	// reads the snapshot's TEAM ratio (own plus allied combat units against the same remembered enemy army) against the learned floor crawl.parity_floor_pct, whose prior is the difficulty-scaled
	// ArmyParityPct. The gate order, the other gates and the other readers of CombatRatioPct are unchanged. Off = the master gate (e).
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlParityTeam;

		/// <summary>Read by the situation snapshot too (N1: the team pass runs only while this is on).</summary>
		internal bool CrawlParityTeamOn => Info.CrawlParityTeam && Info.UseCrawlSafety && Info.DriveBaseCrawl && !IsTraitDisabled
			&& !ablateCrawlParityTeam.Off(player, AblationIds.CrawlParityTeam);

		const int CrawlParityFloorRefreshTicks = 250;
		int crawlParityFloorTick = int.MinValue;
		int crawlParityFloorPrior = int.MinValue;
		int crawlParityFloor;

		// The learned floor (knob crawl.parity_floor_pct, bounds 20..150, prior = the difficulty-scaled ArmyParityPct): refreshed at most every 250 ticks or when the prior changes,
		// read through the learned-knob seam of the refinery knobs. N2: the credit steps (up on a lost link after a pass, down on a quiet parity pause at the bound) are in ExpansionPlannerBotModule.CrawlFlapGuard.
		int CrawlParityFloorLearned(int priorPct)
		{
			var tick = world.WorldTick;
			if (crawlParityFloorTick == int.MinValue || priorPct != crawlParityFloorPrior || tick - crawlParityFloorTick >= CrawlParityFloorRefreshTicks || tick < crawlParityFloorTick)
			{
				crawlParityFloorTick = tick;
				crawlParityFloorPrior = priorPct;
				crawlParityFloor = CrawlParityTeam.Floor(RefineryKnobs, priorPct);
			}

			return crawlParityFloor;
		}

		// Gate (e) with the row on: null = admits, else the refusal reason ("army parity team {ratio}<{floor}").
		string CrawlParityTeamRefusal(BotSituation situation, int legacyFloor)
		{
			var floor = CrawlParityFloorLearned(legacyFloor);
			var ratio = situation.TeamCombatRatioPct;
			var admits = ArmyParityAdmits(ratio, floor);
#if CAMEO_DEV_LOGGING
			RecordCrawlParity(situation, ratio, floor, admits);
#endif
#if CAMEO_DEV_LOGGING
			// LEARN-PARITY-SIGNAL-01: was this pass or refusal close to the floor? The pass mark is read and cleared by NoteParityAdmit, the refusal mark by NoteParityPauseBound.
			parityPassMarginal = admits && CrawlParityHold.PassIsMarginal(ratio, floor);
			parityRefusalMarginal = !admits && CrawlParityHold.RefusalIsMarginal(ratio, floor);
#endif
			return admits ? null : CrawlParityTeam.RefusalText(ratio, floor);
		}

#if CAMEO_DEV_LOGGING
		int crawlParityRowTick = -1;
		bool crawlParityRowVerdict;
		int crawlParityRowRatio;

		// The decision row crawl_parity: on a verdict change, a ratio move of 10 or more, else every 1500 ticks. Observation only.
		void RecordCrawlParity(BotSituation situation, int ratio, int floor, bool admits)
		{
			var tick = world.WorldTick;
			if (!CrawlDecisionLogOn || !CrawlParityTeam.RowDue(crawlParityRowTick, crawlParityRowVerdict, crawlParityRowRatio, admits, ratio, tick))
				return;

			crawlParityRowTick = tick;
			crawlParityRowVerdict = admits;
			crawlParityRowRatio = ratio;
			var parity = situation.TeamParity;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_parity")
				.Long("own", parity.Own)
				.Long("ally", parity.Ally)
				.Long("enemy", parity.Enemy)
				.Int("ratio", ratio)
				.Int("legacy_ratio", situation.CombatRatioPct)
				.Int("floor", floor)
				.Str("verdict", admits ? "admit" : "refuse")
				.Bool("team_built", parity.Built)
				.Int("pause_since", crawlPauseSince)
				.Bool("clock_held", crawlParityHold.HoldsClock(crawlCommitIndex, tick, CrawlMaxPauseTicks(), !admits, CrawlParityClockHoldOn, CrawlPauseBoundOn)));
		}
#endif
	}
}
