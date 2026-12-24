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
#if CAMEO_DEV_LOGGING
using System;
using OpenRA.Mods.CA.Traits;
#endif

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7), DEV only: the row crawl_admission, one per crawl plan on a change of (field, verdict, deciding gate), else every 750 ticks.
	// It shows what the safety gate read today (threat at the frontier and at the aim, guard, cover at the frontier, the parity ratios) and, beside it, the two inputs design D5 reads instead:
	// the highest remembered threat along the route nodes with its cell, and the cover at the aim. Observation only: it reads the same fog-honest providers the gate reads and writes one
	// log row; no order, cash, random draw or planner field changes. A release build compiles the call away (Conditional) and the body out (#if).
	public partial class ExpansionPlannerBotModule
	{
#if CAMEO_DEV_LOGGING
		string crawlAdmissionRowKey;
		int crawlAdmissionRowTick = int.MinValue / 2;
		string crawlAdmissionSource = CrawlAdmissionRule.SourceNone;
		int crawlAdmissionCorridorRecent;
#endif

		// Review N1/N4: what decided the contested-front step of this plan (none, ends, aim_cover = the loosening, corridor_guarded, corridor_escort = an escort request was
		// published for the route) and the recent route threat it read. DEV only; the row logs it as decided_by and corridor_recent.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void NoteCrawlAdmissionSource(string source, int corridorRecent)
		{
#if CAMEO_DEV_LOGGING
			crawlAdmissionSource = source;
			crawlAdmissionCorridorRecent = corridorRecent;
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void NoteCrawlAdmission(bool gateAdmits, bool mandatoryPower, CPos? frontier, List<(CPos Cell, int Value)> guards, List<(CPos Cell, int Value)> defences)
		{
#if CAMEO_DEV_LOGGING
			if (!CrawlDecisionLogOn || Target == null)
				return;

			var tick = world.WorldTick;
			var field = Target.Value.Index;
			var gateOn = Info.UseCrawlSafety;
			var verdict = CrawlAdmission.Verdict(gateOn, gateAdmits, mandatoryPower);
			var refusal = gateOn && !gateAdmits ? safetyRefusal : null;
			var deciding = CrawlAdmission.Deciding(refusal);
			var key = field + "|" + verdict + "|" + deciding + "|" + crawlAdmissionSource;
			if (!CrawlAdmission.RowDue(crawlAdmissionRowKey, crawlAdmissionRowTick, key, tick))
				return;

			crawlAdmissionRowKey = key;
			crawlAdmissionRowTick = tick;

			var aim = crawlTargetEdge;
			var threatFrontier = frontier.HasValue ? threatProviders.MergedThreatAt(frontier.Value) : 0;
			var threatAim = aim.HasValue ? threatProviders.MergedThreatAt(aim.Value) : 0;

			// D5 (ii), shadow: the highest remembered threat on the route nodes from the farthest attached node to the goal.
			var corridorMax = Math.Max(threatFrontier, threatAim);
			var corridorCell = threatAim > threatFrontier ? aim : frontier;
			var nodes = 0;
			var path = crawlRouteSearch != null && crawlRouteGoal == field ? crawlRouteSearch.Path : null;
			if (path != null)
			{
				for (var k = 0; k < CrawlAdmission.SampleNodes; k++)
				{
					var index = CrawlAdmission.SampleIndex(crawlRouteBestAttached, path.Count, CrawlAdmission.SampleNodes, k);
					if (index < 0)
						break;

					nodes++;
					var threat = threatProviders.MergedThreatAt(path[index]);
					if (threat > corridorMax)
					{
						corridorMax = threat;
						corridorCell = path[index];
					}
				}
			}

			var guard = 0;
			if (frontier.HasValue)
			{
				var guardRadiusSq = (long)Info.GuardRadiusCells * Info.GuardRadiusCells;
				foreach (var g in guards)
					if ((g.Cell - frontier.Value).LengthSquared <= guardRadiusSq)
						guard += g.Value;
			}

			var coverFrontier = frontier.HasValue ? FrontCoverValue(frontier.Value, defences) : 0;
			var coverAim = aim.HasValue ? FrontCoverValue(aim.Value, defences) : 0;

			// D5 (iv), shadow: the MIDDLE-01 exemption tested at the aim instead of the frontier.
			var exemptByAim = !CrawlParityTeam.GateApplies(Info.CrawlParityCoverExempt, aim.HasValue, coverAim, Info.FrontCoverMinValue);

			var situation = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation;
			var hasPresence = crawlPresenceLogged.TryGetValue(field, out var presence);
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_admission")
				.Str("reason", deciding)
				.Int("field", field)
				.Str("verdict", verdict)
				.Str("detail", refusal ?? "")
				.Bool("mandatory_power", mandatoryPower)
				.Bool("has_frontier", frontier.HasValue)
				.Int("fx", frontier?.X ?? -1)
				.Int("fy", frontier?.Y ?? -1)
				.Bool("has_aim", aim.HasValue)
				.Int("ax", aim?.X ?? -1)
				.Int("ay", aim?.Y ?? -1)
				.Int("threat_frontier", threatFrontier)
				.Int("threat_aim", threatAim)
				.Int("corridor_max", corridorMax)
				.Int("corridor_x", corridorCell?.X ?? -1)
				.Int("corridor_y", corridorCell?.Y ?? -1)
				.Int("corridor_nodes", nodes)
				.Str("decided_by", crawlAdmissionSource)
				.Int("corridor_recent", crawlAdmissionCorridorRecent)
				.Int("corridor_memory_ticks", corridorMemoryTicks)
				.Int("guard", guard)
				.Int("guard_percent", Info.FrontGuardPercent)
				.Int("cover_frontier", coverFrontier)
				.Int("cover_aim", coverAim)
				.Int("cover_min", Info.FrontCoverMinValue)
				.Bool("cover_exempt", gateOn && parityCoverExempt)
				.Bool("cover_exempt_by_aim", exemptByAim)
				.Bool("class_exempt", gateOn && parityClassExempt)
				.Long("enemy_remembered", situation?.TeamParity.Enemy ?? -1)
				.Int("ratio", situation?.CombatRatioPct ?? -1)
				.Int("team_ratio", situation?.TeamCombatRatioPct ?? -1)
				.Int("presence", hasPresence ? presence.Presence : 0)
				.Str("presence_mode", !hasPresence ? "none" : presence.Contest ? CrawlContest.Contest : "yield")
				.Int("commit", crawlCommitIndex));
#endif
		}
	}
}
