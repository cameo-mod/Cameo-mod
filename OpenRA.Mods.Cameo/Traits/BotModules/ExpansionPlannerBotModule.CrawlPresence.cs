#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-LEARN-01 F6b OBSERVED PRESENCE (ablation row crawl_presence; Orchestrator FIX_PLAN_20261209B_01, F6): see CrawlPresence. The field scoring pass reads the enemy economy the bot has OBSERVED once per pass
	// (IBotObservedEnemyProvider: refineries from a valid frozen snapshot, harvesters seen working; nothing else, no actor lists, no game state), and a field with such sightings inside its claim radius gets their
	// weighted value as threat at its centre, merged with the remembered region threat by the strongest reading. The field's Safety, score and the commit judge's margin all read that threat, so the committed goal
	// is re-judged at the next plan (beaten_by_margin when a free field outscores it), and the rolling route (L2b) weighs its fields by the same Safety. The same threat feeds every reader of the field scores
	// (the MCV planner's site choice, the team expansion), which is the point: no module sends an MCV or a link into a field the bot has seen the enemy settle.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlPresence;
		bool CrawlPresenceOn => Info.CrawlPresence && !ablateCrawlPresence.Off(player, AblationIds.CrawlPresence);

		IBotObservedEnemyProvider[] crawlObservedProviders;
		readonly List<CrawlPresenceSighting> crawlPresenceSightings = new();
		readonly Dictionary<int, (int Presence, bool Contest)> crawlPresenceLogged = new();

		const int CrawlPresenceWeightRefreshTicks = 250;
		int crawlPresenceWeightTick = int.MinValue;
		int crawlPresenceWeight;

		// The learned weight (knob crawl.presence_weight_pct, bounds 10..400, prior Info.CrawlPresenceWeightPct): refreshed at most every 250 ticks, read through the learned-knob seam of the refinery knobs.
		int CrawlPresenceWeightLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (crawlPresenceWeightTick == int.MinValue || tick - crawlPresenceWeightTick >= CrawlPresenceWeightRefreshTicks || tick < crawlPresenceWeightTick)
				{
					crawlPresenceWeightTick = tick;
					crawlPresenceWeight = RefineryLearn.Resolve(RefineryKnobs, CrawlPresence.WeightKnob, CrawlPresence.ClampWeightPct(Info.CrawlPresenceWeightPct),
						CrawlPresence.MinWeightPct, CrawlPresence.MaxWeightPct);
				}

				return crawlPresenceWeight;
			}
		}

		// Once per scoring pass: the observed enemy economy as sightings with their value. Row off: nothing is read.
		void CollectCrawlPresence()
		{
			crawlPresenceSightings.Clear();
			if (!CrawlPresenceOn)
				return;

			crawlObservedProviders ??= self.TraitsImplementing<IBotObservedEnemyProvider>().ToArray();
			var tick = world.WorldTick;
			foreach (var provider in crawlObservedProviders)
			{
				if (provider == null)
					continue;

				foreach (var seen in provider.ObservedEnemyEconomy())
				{
					if (seen.Refinery)
						crawlPresenceSightings.Add(new CrawlPresenceSighting(seen.Location, Info.CrawlPresenceRefineryValue));
					else if (seen.Harvester && CrawlPresence.Fresh(seen.LastSeenTick, tick, Info.CrawlPresenceFreshTicks))
						crawlPresenceSightings.Add(new CrawlPresenceSighting(seen.Location, Info.CrawlPresenceHarvesterValue));
				}
			}
		}

		// The threat of a field: the remembered region threat merged with the observed presence (the strongest reading). Row off: the provider threat as it was.
		int CrawlFieldThreat(int fieldIndex, CPos center, int providerThreat, int guard)
		{
			if (!CrawlPresenceOn || crawlPresenceSightings.Count == 0)
				return providerThreat;

			var presence = CrawlPresence.ThreatAt(center, Info.ClaimRadiusCells, crawlPresenceSightings, CrawlPresenceWeightLearned);

			// crawl_contest (F6d): an enemy settlement the own army outmatches is not threat (the field stays a candidate and is published to the army); below the engage line it is (yield).
			var counted = CrawlContestGate(fieldIndex, center, providerThreat, presence, out var mode);
			RecordCrawlPresence(fieldIndex, presence, providerThreat, guard, mode);
			return CrawlPresence.Merged(providerThreat, counted);
		}

		// The decision row (U4: the crawl is visible): one row per field whenever its observed presence or its mode (yield | contest) changes. Observation only.
		void RecordCrawlPresence(int fieldIndex, int presence, int providerThreat, int guard, string mode)
		{
			if (!CrawlDecisionLogOn)
				return;

			var contest = mode == CrawlContest.Contest;
			if (crawlPresenceLogged.TryGetValue(fieldIndex, out var last) ? last.Presence == presence && last.Contest == contest : presence == 0)
				return;

			crawlPresenceLogged[fieldIndex] = (presence, contest);
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_presence")
				.Int("field", fieldIndex)
				.Int("presence", presence)
				.Int("provider_threat", providerThreat)
				.Int("guard", guard)
				.Int("weight_pct", CrawlPresenceWeightLearned)
				.Str("mode", mode)
				.Int("own", CrawlContestOwnForLog)
				.Int("enemy", CrawlContestEnemyForLog)
				.Int("line_permille", CrawlContestLineForLog)
				.Int("commit", crawlCommitIndex));
		}
	}
}
