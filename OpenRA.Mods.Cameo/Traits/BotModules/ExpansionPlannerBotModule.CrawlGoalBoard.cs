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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL D7 on the team claim board (ablation row crawl_goal_claim_board, neutral; BWM step 5 slice 7 follow-up). The one owner per crawl goal moves from the registry's GoalClaims /
	// ServedGoalClaims to the board key crawlplan:<fieldId>. Same behaviour, simpler state: the claim EXPIRY is the lapse (no progress for the learned crawl.team_claim_stale_ticks = no renewal =
	// the claim frees itself), the first claimant keeps the field (a same-tick race goes to the member the sim plans first; deterministic, no random draw), a reached goal keeps its key
	// until its refinery stands or the refinery-wait window ends (the served-pending key). Needs crawl_team_goal_claim; with the board row off the old registry path runs unchanged
	// (a null board never means "free"). Review N1 of slice 7: every claim is short (stale ticks or the refinery wait) and renewed on progress only, and a defeated member's key is removed
	// by the next claimant (ReleaseDefeatedHolder) while readers skip a defeated holder. At most two keys per member (goal, served-pending); the table is bounded at 64.
	// The allied MCV SITE claims (registry.Claims) stay on the registry: they are not crawl goals. DEV: the team_claim_take row (a taker after a lapse) is not logged on this path, the board
	// does not keep an expired claim's owner; team_claim_lapse is.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlGoalBoard;

		bool CrawlGoalBoardOn => Info.UseCrawlGoalClaimBoard && CrawlTeamGoalClaimOn && !ablateCrawlGoalBoard.Off(player, AblationIds.CrawlGoalClaimBoard) && TeamClaims() != null;

		// My two keys on the board: the goal I crawl to, and the goal I reached whose refinery does not stand yet (until the wait ends).
		int boardGoalField = -1;
		int boardServedField = -1;
		int boardServedUntil = int.MinValue;
		int boardGoalProgressTick = int.MinValue;

		/// <summary>A live ally (not me, not defeated) that holds the crawl key of <paramref name="field"/> on the board. A defeated holder is as good as none.</summary>
		bool AllyHoldsGoalOnBoard(TeamClaimBoard board, int field, int tick)
		{
			var holder = board.Holder(player, TeamClaimKeys.CrawlPlan(field), tick);
			return holder != null && holder != player && holder.WinState == WinState.Undefined && holder.IsAlliedWith(player);
		}

		/// <summary>PICK on the board: the candidates without the fields a live ally holds. My own committed goal stays. The same array comes back when nothing is held.</summary>
		FieldScore[] WithoutAllyGoalsOnBoard(TeamClaimBoard board, FieldScore[] candidates)
		{
			var tick = world.WorldTick;
			if (board.LiveCount(tick) == 0)
				return candidates;

			List<FieldScore> kept = null;
			for (var i = 0; i < candidates.Length; i++)
			{
				var f = candidates[i];
				var held = f.Index != crawlCommitIndex && AllyHoldsGoalOnBoard(board, f.Index, tick);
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

		/// <summary>C7 on the board, for my committed goal: a live ally holds its key (my claim lapsed and the ally took the field, or I was refused at the claim).</summary>
		bool TeamGoalTakenOnBoard(TeamClaimBoard board, int goalIndex) => AllyHoldsGoalOnBoard(board, goalIndex, world.WorldTick);

		// The end of the goal I held on the board: a goal just reached keeps its key served-pending (C8, until the refinery wait ends), anything else gives the key back.
		void EndBoardGoal(TeamClaimBoard board, int tick)
		{
			if (boardGoalField < 0)
				return;

			var until = ServedPendingEnd(boardGoalField, tick);
			if (until > tick)
			{
				// One served-pending key per member: a second reached field inside the window replaces the first.
				if (boardServedField >= 0 && boardServedField != boardGoalField)
					board.Release(player, TeamClaimKeys.CrawlPlan(boardServedField));

				if (board.TryClaim(player, TeamClaimKeys.CrawlPlan(boardGoalField), tick, until) is ClaimOutcome.Taken or ClaimOutcome.Renewed)
				{
					boardServedField = boardGoalField;
					boardServedUntil = until;
				}
			}
			else
				board.Release(player, TeamClaimKeys.CrawlPlan(boardGoalField));

			boardGoalField = -1;
		}

		/// <summary>The board form of <see cref="SyncCrawlTeamGoalClaim"/>: once per plan, after the goal of this plan is settled, claim, renew on route progress, or give the key back.</summary>
		void SyncCrawlGoalOnBoard(TeamClaimBoard board)
		{
			var tick = world.WorldTick;
			var stale = TeamClaimStaleLearned;

			// C8: my served-pending key ends when my refinery stands at the field or its window is over (the expiry would end it too).
			if (boardServedField >= 0 && (tick >= boardServedUntil || resourceMap.GetIndice(boardServedField)?.PlayerRefineryCount > 0))
			{
				board.Release(player, TeamClaimKeys.CrawlPlan(boardServedField));
				boardServedField = -1;
			}

			var goalIndex = crawlCommitIndex;
			if (goalIndex < 0)
			{
				teamGoalOlderAllySites = null;
				EndBoardGoal(board, tick);
				return;
			}

			var dist = Target is FieldScore target && target.Index == goalIndex ? CrawlDistanceTo(target.Center) : int.MaxValue;
			var key = TeamClaimKeys.CrawlPlan(goalIndex);
			if (boardGoalField != goalIndex)
			{
				// Review B1 (R_CRAWL_S2CD): the plan that reaches a goal usually commits the next one at once. The reached goal keeps its key served-pending BEFORE the new claim.
				EndBoardGoal(board, tick);

				var outcome = board.TryClaim(player, key, tick, tick + stale);
				if (outcome == ClaimOutcome.Refused && board.ReleaseDefeatedHolder(player, key))
					outcome = board.TryClaim(player, key, tick, tick + stale);

				if (outcome == ClaimOutcome.Refused)
				{
					// A live ally holds the field and committed first: the first committer keeps it; I give the goal back at once.
					RecordCrawlGoalReleased(CrawlGoalHold.TeamTaken);
					crawlCommitIndex = -1;
					teamGoalOlderAllySites = null;
					return;
				}

				if (outcome is not (ClaimOutcome.Taken or ClaimOutcome.Renewed))
					return; // Full or not armed: the goal goes on unclaimed this plan and asks again at the next one (the table frees itself by expiry).

				if (boardServedField == goalIndex)
					boardServedField = -1; // the same field again: its key is my goal key now

				boardGoalField = goalIndex;
				boardGoalProgressTick = tick;
				teamGoalBestDist = dist;
				teamGoalLapseNoted = false;
				teamGoalOlderAllySites = AllySiteClaims(ExpansionClaims);
			}
			else if (dist < teamGoalBestDist)
			{
				// Route progress renews the claim: expiry = this tick + my stale. A lapse is terminal for the old claim: if an ally took the field meanwhile the renew is Refused
				// and TeamGoalTakenOnBoard ends my goal at the next plan.
				teamGoalBestDist = dist;
				boardGoalProgressTick = tick;
				teamGoalLapseNoted = false;
				board.TryClaim(player, key, tick, tick + stale);
			}
			else if (!teamGoalLapseNoted && (long)tick - boardGoalProgressTick >= stale)
			{
				teamGoalLapseNoted = true;
				RecordTeamClaimLapse(new CrawlGoalHold.Claim(goalIndex, Seat, tick, boardGoalProgressTick, -1, stale), stale, tick);
			}
		}
	}
}
