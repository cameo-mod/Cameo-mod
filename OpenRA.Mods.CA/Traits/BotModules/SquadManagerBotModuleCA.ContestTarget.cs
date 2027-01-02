#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-BLOB-01 F1e E1 (row tl_contest_target): the team leader is the first consumer of IBotContestTargetProvider (CRAWL-LEARN-01 F6d, USER 12-06 "contest the middle"). The
	/// contest target is a tier of the leader's order-target pick, after the focus tier and before the plain pick (both pick paths), decided by <see cref="TeamLeadContest.Choose"/>.
	/// It issues nothing itself: a taken target goes through the existing order path (TeamLeadPickOrderTarget, the F1a blocking-civilian check, then TeamLeadIssue with its gather,
	/// leases and bars), so there is no second issuer.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateTlContestTarget;
		IBotContestTargetProvider[] contestProviders;
		readonly List<BotContestTarget> contestTargetsMerged = new();

		/// <summary>E1 (Fable C1): the own value the gate reads, set only around a pick that judges a launch: the ready blob at publish, the committed value at a rally promotion. -1 = the tier is skipped.</summary>
		long teamLeadContestOwn = -1;
		int teamLeadContestLogTick = -1000;

		/// <summary>F1e E1: needs the team leader; the provider (crawl_contest) is resolved once, an absent or disabled one reports nothing.</summary>
		internal bool TeamLeadContestTargetOn => TeamLeadOn && Info.TeamLeadContestTarget && !ablateTlContestTarget.Off(Player, AblationIds.TeamLeadContestTarget);

		IReadOnlyList<BotContestTarget> TeamLeadContestTargets()
		{
			contestProviders ??= Player.PlayerActor.TraitsImplementing<IBotContestTargetProvider>().ToArray();
			if (contestProviders.Length == 1)
				return contestProviders[0].ContestTargets ?? System.Array.Empty<BotContestTarget>();

			contestTargetsMerged.Clear();
			foreach (var p in contestProviders)
				if (p.ContestTargets is { } list)
					contestTargetsMerged.AddRange(list);

			return contestTargetsMerged;
		}

		/// <summary>
		/// E1, the contest tier of the order-target pick. True = the target is the observed enemy cell of the freshest usable contest target nearest <paramref name="from"/>, or the
		/// enemy actor the seat can view on that cell now. False = the tier is off, skipped or below the line (the plain pick runs). Fog-honest: the cells are what the planner saw;
		/// an actor is taken only if it is viewable now (visibility is tested before its owner is read). A cell target (id 0) is followed like a hunt cell and moves on once explored
		/// (Fable N1, accepted). An issued order keeps its target when the planner later withdraws the field (Fable N3: the army finishes what it started; F1b re-plans a stall).
		/// </summary>
		bool TeamLeadContestPick(WPos from, int now, out WPos target, out uint actorId)
		{
			target = default;
			actorId = 0;
			if (!TeamLeadContestTargetOn || teamLeadContestOwn < 0)
				return false;

			var targets = TeamLeadContestTargets();
			if (targets.Count == 0)
				return false;

			var line = TeamLeadEngageLinePermille();
			var homeDefence = StalemateUrgency?.StalemateHomeThreat == true;
			var pick = TeamLeadContest.Choose(targets, now, Info.TeamLeadContestFreshTicks, World.Map.CellContaining(from), teamLeadContestOwn,
				cell => TeamLeadObservedEnemyAt(World.Map.CenterOfCell(cell)), line, homeDefence, teamLeadAllInPicking);

			TeamLeadContestLog(pick, pick.Index >= 0 ? targets[pick.Index].FieldIndex : -1, now);
			if (!pick.IsTaken)
				return false;

			target = World.Map.CenterOfCell(pick.Cell);
			foreach (var a in World.ActorMap.GetActorsAt(pick.Cell))
			{
				// Visibility first, as TeamLeadObservedEnemyAt (Fable F1d N1).
				if (a.IsDead || !a.IsInWorld || !a.CanBeViewedByPlayer(Player) || a.Owner == null || Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;

				if (DisguiseFools(a, Player.PlayerActor))
					continue;

				target = a.CenterPosition;
				actorId = a.ActorID;
				break;
			}

			return true;
		}

		/// <summary>E1 decision row (topic tl_contest_target): taken always; a skip at most once per 250 ticks.</summary>
		void TeamLeadContestLog(TeamLeadContest.Pick pick, int field, int now)
		{
			if (!DecisionLogOn || (!pick.IsTaken && now - teamLeadContestLogTick < 250))
				return;

			teamLeadContestLogTick = now;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tl_contest_target")
				.Str("reason", pick.Reason)
				.Int("field", field)
				.Int("x", pick.Index >= 0 ? pick.Cell.X : -1)
				.Int("y", pick.Index >= 0 ? pick.Cell.Y : -1)
				.Long("own", pick.Own)
				.Long("enemy", pick.Enemy)
				.Long("need", EngageQuote.Needed(pick.Enemy, pick.Line))
				.Int("line", pick.Line));
		}
	}
}
