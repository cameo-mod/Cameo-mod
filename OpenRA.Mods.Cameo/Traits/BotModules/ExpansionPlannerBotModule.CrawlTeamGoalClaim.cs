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
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S2, D7 ONE OWNER PER GOAL (ablation row crawl_team_goal_claim; checklist 02 C7 and C8). The pure rules are CrawlGoalHold's claim functions.
	// A committed crawl goal is published on the team registry (ExpansionRegistry.GoalClaims, one claim per bot) with its commit tick and the tick of its last route progress.
	//   - PICK: a field an ally's claim holds leaves my candidates. A lapsed claim (no progress for crawl.team_claim_stale_ticks) holds nothing.
	//   - COMMITTED GOAL (C7): an ally's claim takes my goal only when it outranks my commit (older tick; equal tick = lower seat) or when my own claim has lapsed. An ally's MCV site
	//     claim that appeared after my commit no longer makes my goal ineligible (the sites that existed at my commit still do).
	//   - REACHED (C8): my claim stays published, served-pending, until my refinery stands at the field or the refinery-wait window ends, so no ally picks the field in between.
	//   - An ally's refinery already standing at my goal ends it as team_served.
	// Review N7: a claim names its field by the resource-map indice index. That is the same field for every bot only because all bots share ONE ResourceMapBotModule definition in
	// ai.yaml (the same grid). A per-personality or per-difficulty ResourceMapBotModule would break D7; CrawlTeamGoalClaimWiringTest pins the single definition.
	// Registry state is sim state on the bot host, read at each plan; integer ticks only, no random draw. Work per plan: one pass over the (at most team-size) claims and one frontier
	// distance for the committed goal; nothing per tick.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlTeamGoalClaim;
		AblationLatch ablateCrawlAllyRefineryReach; // CRAWL-ALLYREF-01 row crawl_allyref_01 (DEV provider only; release = on)

		// CRAWL-ALLYREF-01 verdict cache: (field, allied refinery actor) -> the walk's verdict and the bound it was computed for. Entries are dropped per refinery when that refinery leaves or arrives.
		readonly Dictionary<(CPos Field, uint Refinery), (int Bound, bool Reached)> allyRefineryReachCache = new();
		readonly HashSet<uint> allyRefineryReachIds = new();
		int allyRefineryReachTick = int.MinValue;
		bool CrawlTeamGoalClaimOn => Info.CrawlTeamGoalClaim && CrawlGoalHoldOn && !ablateCrawlTeamGoalClaim.Off(player, AblationIds.CrawlTeamGoalClaim);

		const int TeamClaimStaleRefreshTicks = 250;
		int teamClaimStaleTick = int.MinValue;
		int teamClaimStale;

		// The learned stale lapse (knob crawl.team_claim_stale_ticks, bounds 750..3000, prior Info.CrawlTeamClaimStaleTicks): refreshed at most every 250 ticks through the learned-knob seam.
		int TeamClaimStaleLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (teamClaimStaleTick == int.MinValue || tick - teamClaimStaleTick >= TeamClaimStaleRefreshTicks || tick < teamClaimStaleTick)
				{
					teamClaimStaleTick = tick;
					teamClaimStale = RefineryLearn.Resolve(RefineryKnobs, CrawlGoalHold.StaleKnob, CrawlGoalHold.ClampStaleTicks(Info.CrawlTeamClaimStaleTicks),
						CrawlGoalHold.MinStaleTicks, CrawlGoalHold.MaxStaleTicks);
				}

				return teamClaimStale;
			}
		}

		// My claim's own bookkeeping (the claim itself lives on the registry).
		bool teamGoalPublished;
		bool teamGoalLapseNoted;
		int teamGoalBestDist = int.MaxValue;

		// C7: the allied MCV site claims that existed when I committed. Only these can make my committed goal ineligible; a site an ally claims later cannot.
		HashSet<CPos> teamGoalOlderAllySites;

		// The best-ranked claim of a live ally on `field` that still holds it (not lapsed, or served-pending). False = no ally holds the field.
		bool TryAllyGoalHolder(ExpansionRegistry registry, int field, int tick, int stale, out CrawlGoalHold.Claim holder)
		{
			holder = default;
			var found = false;

			// Two slots per bot: the goal it crawls to, and the goal it reached whose refinery does not stand yet (C8). The order of the dictionaries does not matter: the best rank
			// wins, and ranks are total (tick, then seat).
			for (var slot = 0; slot < 2; slot++)
				foreach (var (owner, claim) in slot == 0 ? registry.GoalClaims : registry.ServedGoalClaims)
				{
					if (owner == player || claim.Field != field || owner.WinState != WinState.Undefined || !owner.IsAlliedWith(player))
						continue;

					if (!CrawlGoalHold.Holds(claim, tick, stale))
						continue;

					if (!found || CrawlGoalHold.Outranks(claim.CommitTick, claim.Seat, holder.CommitTick, holder.Seat))
					{
						holder = claim;
						found = true;
					}
				}

			return found;
		}

		// A lapsed claim of a live ally on `field` (for the taker's DEV row).
		bool TryAllyLapsedClaim(ExpansionRegistry registry, int field, int tick, int stale, out CrawlGoalHold.Claim lapsed)
		{
			lapsed = default;
			foreach (var (owner, claim) in registry.GoalClaims)
				if (owner != player && claim.Field == field && owner.WinState == WinState.Undefined && owner.IsAlliedWith(player)
					&& CrawlGoalHold.IsTakeAfterLapse(claim, tick, stale))
				{
					lapsed = claim;
					return true;
				}

			return false;
		}

		/// <summary>PICK: the candidates without the fields an ally's claim holds. My own committed goal is never removed here (C7 judges it). The same array comes back when nothing is held.</summary>
		FieldScore[] WithoutAllyGoals(FieldScore[] candidates)
		{
			if (!CrawlTeamGoalClaimOn || candidates.Length == 0)
				return candidates;

			if (CrawlGoalBoardOn)
				return WithoutAllyGoalsOnBoard(TeamClaims(), candidates);

			var registry = ExpansionClaims;
			if (registry.GoalClaims.Count == 0 && registry.ServedGoalClaims.Count == 0)
				return candidates;

			var tick = world.WorldTick;
			var stale = TeamClaimStaleLearned;
			List<FieldScore> kept = null;
			for (var i = 0; i < candidates.Length; i++)
			{
				var f = candidates[i];
				var held = f.Index != crawlCommitIndex && TryAllyGoalHolder(registry, f.Index, tick, stale, out var holder)
					&& CrawlGoalHold.AllyClaimBlocksPick(holder, tick, stale);
				if (held && kept == null)
				{
					kept = new List<FieldScore>(candidates.Length);
					for (var j = 0; j < i; j++)
						kept.Add(candidates[j]);
				}
				else if (!held)
					kept?.Add(f);
			}

			return kept == null ? candidates : kept.ToArray();
		}

		// My claim on the committed goal as the registry holds it; a goal with no published claim yet (a load, the row just armed) ranks as committed now.
		CrawlGoalHold.Claim MyGoalClaim(ExpansionRegistry registry, int goalIndex, int tick) =>
			registry.GoalClaims.TryGetValue(player, out var mine) && mine.Field == goalIndex
				? mine
				: new CrawlGoalHold.Claim(goalIndex, Seat, tick, tick, -1, TeamClaimStaleLearned);

		/// <summary>C7, for my committed goal: an ally's claim that holds the field and outranks my commit, or that holds it while my own claim has lapsed, takes it (reason team_taken).</summary>
		bool TeamGoalTaken(int goalIndex)
		{
			if (!CrawlTeamGoalClaimOn)
				return false;

			if (CrawlGoalBoardOn)
				return TeamGoalTakenOnBoard(TeamClaims(), goalIndex);

			var registry = ExpansionClaims;
			if (registry.GoalClaims.Count == 0 && registry.ServedGoalClaims.Count == 0)
				return false;

			var tick = world.WorldTick;
			var stale = TeamClaimStaleLearned;
			return TryAllyGoalHolder(registry, goalIndex, tick, stale, out var holder)
				&& CrawlGoalHold.AllyClaimEvicts(holder, MyGoalClaim(registry, goalIndex, tick), tick, stale);
		}

		// The release of a committed goal an ally took: logged like every other release, with the caller's itinerary head as the pick.
		void ReleaseTeamTakenGoal(int goalIndex, bool present, FieldScore goal, FieldScore[] itinerary)
		{
			var pick = itinerary != null && itinerary.Length > 0 ? itinerary[0].Index : -1;
			SaveReleasedCommit(goalIndex);
			RecordCrawlGoal("crawl_goal_release", CrawlGoalHold.TeamTaken, goalIndex, present ? goal.Hops : -1, -1, CrawlCommitMarginLearned, pick);
			crawlCommitIndex = -1;
		}

		// An ally's refinery already stands at the goal (within the claim radius of its centre): the field is served for the team. Reads the per-tick context of the MCV gate (visible allied refineries).
		// CRAWL-ALLYREF-01 (switch CrawlAllyRefineryReach, row crawl_allyref_01): with a harvester locomotor the refinery must also be reached by a harvester walk from the field within the learned
		// path bound (AllyRefineryReach). Verdicts are cached per (field, refinery actor). A walk that runs out of the fixed probe budget of this call counts that refinery as not
		// serving this pass and is not cached. No locomotor = the radial test alone, as before.
		bool AllyRefineryServes(CPos center)
		{
			var allied = ExpandContext()?.AllyRefineries;
			if (allied == null)
				return false;

			var radiusSq = Info.ClaimRadiusCells * Info.ClaimRadiusCells;
			var locomotor = Info.CrawlAllyRefineryReach && !ablateCrawlAllyRefineryReach.Off(player, AblationIds.CrawlAllyRefineryReach)
				? HarvesterSpecs().FirstOrDefault(s => s.Locomotor != null).Locomotor
				: null;
			if (locomotor == null)
			{
				foreach (var cell in allied)
					if ((cell - center).LengthSquared <= radiusSq)
						return true;

				return false;
			}

			var bound = RefineryLearn.Resolve(RefineryKnobs, AllyRefineryReach.PathBoundKnob, Info.AllyRefineryPathBound, 1, 64);
			RefreshAllyRefineryReachIds();
			var probesLeft = AllyRefineryReach.ProbeCap;
			System.Func<CPos, bool> passable = c => world.Map.Contains(c) && locomotor.MovementCostForCell(c) != OpenRA.Mods.Common.Pathfinder.PathGraph.MovementCostForUnreachableCell;
			foreach (var refinery in snapshot.AllyRefineries)
			{
				if (!IsVisibleAlly(refinery) || (refinery.Location - center).LengthSquared > radiusSq)
					continue;

				var key = (center, refinery.ActorID);
				if (allyRefineryReachCache.TryGetValue(key, out var known) && known.Bound == bound)
				{
					if (known.Reached)
						return true;

					continue;
				}

				var verdict = AllyRefineryReach.Reaches(center, refinery.Location, bound, passable, ref probesLeft);
				if (verdict == AllyReachVerdict.OutOfBudget)
					continue; // not cached: the next pass walks again with a fresh budget

				allyRefineryReachCache[key] = (bound, verdict == AllyReachVerdict.Reached);
				if (verdict == AllyReachVerdict.Reached)
					return true;
			}

			return false;
		}

		// The allied refineries this tick sees, compared with the last tick's: a refinery that left or arrived drops every verdict about it. Once per tick, not per field.
		void RefreshAllyRefineryReachIds()
		{
			var now = world.WorldTick;
			if (allyRefineryReachTick == now)
				return;

			allyRefineryReachTick = now;
			var current = new HashSet<uint>();
			foreach (var a in snapshot.AllyRefineries)
				if (IsVisibleAlly(a))
					current.Add(a.ActorID);

			foreach (var id in allyRefineryReachIds)
				if (!current.Contains(id))
					ForgetAllyRefineryVerdicts(id);

			foreach (var id in current)
				if (!allyRefineryReachIds.Contains(id))
					ForgetAllyRefineryVerdicts(id);

			allyRefineryReachIds.Clear();
			allyRefineryReachIds.UnionWith(current);
		}

		void ForgetAllyRefineryVerdicts(uint refinery)
		{
			foreach (var key in allyRefineryReachCache.Keys.Where(k => k.Refinery == refinery).ToList())
				allyRefineryReachCache.Remove(key);
		}

		// The allied MCV site claims on the registry right now (C7 snapshot at my commit).
		HashSet<CPos> AllySiteClaims(ExpansionRegistry registry)
		{
			var sites = new HashSet<CPos>();
			foreach (var key in registry.Claims.Keys)
				if (key.Owner != player && key.Owner.IsAlliedWith(player))
					sites.Add(key.Site);

			return sites;
		}

		/// <summary>
		/// C7: the claim centres that may make <paramref name="field"/> ineligible. For every field but my committed goal: the list as given. For my committed goal: without the sites an ally
		/// claimed after my commit (a site I claim too stays). A null list (the fresh read of the spend check) is read live first, so the link is judged by the same rule as the goal.
		/// </summary>
		IReadOnlyList<CPos> GoalClaimCenters(int field, IReadOnlyList<CPos> teamClaimCenters)
		{
			if (field < 0 || field != crawlCommitIndex || teamGoalOlderAllySites == null || !CrawlTeamGoalClaimOn)
				return teamClaimCenters;

			// Review N2: one answer per tick, input list and registry size (the MCV long-site gate asks per field). A claim added and another removed inside one tick would be seen
			// one tick late; the plan snapshot has the same age.
			var registry = ExpansionClaims;
			var tick = world.WorldTick;
			if (goalCentersTick == tick && goalCentersField == field && goalCentersCount == registry.Claims.Count && ReferenceEquals(goalCentersIn, teamClaimCenters))
				return goalCentersOut;

			goalCentersTick = tick;
			goalCentersField = field;
			goalCentersCount = registry.Claims.Count;
			goalCentersIn = teamClaimCenters;
			goalCentersOut = FilterGoalClaimCenters(registry, teamClaimCenters);
			return goalCentersOut;
		}

		int goalCentersTick = int.MinValue;
		int goalCentersField = -1;
		int goalCentersCount = -1;
		IReadOnlyList<CPos> goalCentersIn;
		IReadOnlyList<CPos> goalCentersOut;

		IReadOnlyList<CPos> FilterGoalClaimCenters(ExpansionRegistry registry, IReadOnlyList<CPos> teamClaimCenters)
		{
			HashSet<CPos> newer = null;
			foreach (var key in registry.Claims.Keys)
				if (key.Owner != player && key.Owner.IsAlliedWith(player) && !teamGoalOlderAllySites.Contains(key.Site) && !registry.Claims.ContainsKey((player, key.Site)))
					(newer ??= new HashSet<CPos>()).Add(key.Site);

			if (newer == null)
				return teamClaimCenters;

			var centers = teamClaimCenters ?? LiveExpansionClaimCenters();
			var kept = new List<CPos>(centers.Count);
			foreach (var c in centers)
				if (!newer.Contains(c))
					kept.Add(c);

			return kept;
		}

		// C8: the end of the served-pending window of a goal I just reached, or -1 when the field was not reached. The window is the refinery-wait park of the "field reached" step; a goal the
		// judge released as reached without that park gets a window of the same length.
		int heldReachedField = -1;
		int heldReachedTick = int.MinValue;

		void NoteHeldGoalReached(int field)
		{
			heldReachedField = field;
			heldReachedTick = world.WorldTick;
		}

		int ServedPendingEnd(int field, int tick)
		{
			if (crawlRefineryParkedUntil.TryGetValue(field, out var until) && tick < until)
				return until;

			return heldReachedField == field && heldReachedTick == tick ? tick + System.Math.Max(1, Info.CrawlNoAdvanceParkTicks) : -1;
		}

		// C8: a claim whose goal was reached at this plan moves to the served-pending slot (one per bot; a second reached field inside the window replaces the first). A goal that
		// ended for another reason has no window (ServedPendingEnd answers -1) and nothing is kept.
		void KeepReachedClaimServedPending(ExpansionRegistry registry, in CrawlGoalHold.Claim ended, int tick)
		{
			var until = ServedPendingEnd(ended.Field, tick);
			if (until > tick)
				registry.ServedGoalClaims[player] = new CrawlGoalHold.Claim(ended.Field, ended.Seat, ended.CommitTick, ended.LastProgressTick, until, ended.StaleTicks);
		}

		/// <summary>
		/// Once per plan, after the goal of this plan is settled: publish, refresh or drop my claim.
		/// Committed: a new goal gets a claim committed now; a frontier that came nearer to the goal is route progress (a lapsed claim restarts its rank, CrawlGoalHold.AfterProgress).
		/// Not committed: a goal just reached keeps its claim served-pending (C8) until my refinery stands there or the window ends; anything else drops the claim.
		/// </summary>
		void SyncCrawlTeamGoalClaim()
		{
			if (!CrawlTeamGoalClaimOn)
			{
				if (teamGoalPublished)
				{
					var shared = ExpansionClaims;
					shared.GoalClaims.Remove(player);
					shared.ServedGoalClaims.Remove(player);
					teamGoalPublished = false;
					teamGoalOlderAllySites = null;
				}

				return;
			}

			if (CrawlGoalBoardOn)
			{
				SyncCrawlGoalOnBoard(TeamClaims());
				return;
			}

			var registry = ExpansionClaims;
			var tick = world.WorldTick;
			var stale = TeamClaimStaleLearned;

			// C8: my served-pending claim ends when my refinery stands at the field or its window is over.
			if (registry.ServedGoalClaims.TryGetValue(player, out var served)
				&& (!CrawlGoalHold.ServedPending(served, tick) || resourceMap.GetIndice(served.Field)?.PlayerRefineryCount > 0))
				registry.ServedGoalClaims.Remove(player);

			var had = registry.GoalClaims.TryGetValue(player, out var mine);
			var goalIndex = crawlCommitIndex;
			if (goalIndex < 0)
			{
				teamGoalOlderAllySites = null;
				if (!had)
					return;

				// The goal ended at this plan and nothing new is committed.
				KeepReachedClaimServedPending(registry, mine, tick);
				registry.GoalClaims.Remove(player);
				return;
			}

			var dist = Target is FieldScore target && target.Index == goalIndex ? CrawlDistanceTo(target.Center) : int.MaxValue;
			if (!had || mine.Field != goalIndex)
			{
				// Review B1 (R_CRAWL_S2CD): the plan that reaches a goal usually commits the next one at once. The reached goal keeps its claim served-pending BEFORE the new claim
				// replaces it, or an ally would take the field before my refinery lands.
				if (had)
					KeepReachedClaimServedPending(registry, mine, tick);

				// A commit made outside the filtered candidates (a fallback target, or two bots in the same tick) on a field an ally holds with a better rank is given back at once:
				// the first committer keeps the field, the same tick goes to the lower seat.
				if (TryAllyGoalHolder(registry, goalIndex, tick, stale, out var holder) && CrawlGoalHold.Outranks(holder.CommitTick, holder.Seat, tick, Seat))
				{
					RecordCrawlGoalReleased(CrawlGoalHold.TeamTaken);
					crawlCommitIndex = -1;
					teamGoalOlderAllySites = null;
					registry.GoalClaims.Remove(player);
					return;
				}

				if (TryAllyLapsedClaim(registry, goalIndex, tick, stale, out var lapsed))
					RecordTeamClaimTake(goalIndex, lapsed, tick);

				mine = new CrawlGoalHold.Claim(goalIndex, Seat, tick, tick, -1, stale);
				teamGoalBestDist = dist;
				teamGoalLapseNoted = false;
				teamGoalOlderAllySites = AllySiteClaims(registry);
			}
			else if (dist < teamGoalBestDist)
			{
				teamGoalBestDist = dist;
				mine = CrawlGoalHold.AfterProgress(mine, tick, stale);
				teamGoalLapseNoted = false;
			}
			else if (!teamGoalLapseNoted && CrawlGoalHold.Lapsed(mine, tick, stale))
			{
				teamGoalLapseNoted = true;
				RecordTeamClaimLapse(mine, stale, tick);
			}

			registry.GoalClaims[player] = mine;
			teamGoalPublished = true;
		}

		// DEV rows of design D7: the owner's claim lapsed; a taker committed a field whose previous owner's claim had lapsed. Observation only.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RecordTeamClaimLapse(CrawlGoalHold.Claim mine, int stale, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (!CrawlDecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "team_claim_lapse")
				.Int("field", mine.Field)
				.Int("owner", mine.Seat)
				.Int("last_progress", mine.LastProgressTick)
				.Int("stale", stale));
#endif
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RecordTeamClaimTake(int field, CrawlGoalHold.Claim previous, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (!CrawlDecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "team_claim_take")
				.Int("field", field)
				.Int("from", previous.Seat)
				.Int("last_progress", previous.LastProgressTick));
#endif
		}
	}
}
