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
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-BLOB-01 (F1, FIX_PLAN_20261209B_01). Playtest 12-09B: the team order target was a garrisoned civilian building (actor 147),
	/// because ChangeOwnerOnGarrisoner gives an occupied civilian building to the garrisoner, and every pick tier only asks "enemy?".
	/// F1a (row tl_civilian_last), Orchestrator ruling 12-09: such a building is a real enemy position (the USER garrisons to hold a
	/// flank), so it is not banned. The team pick runs twice: first with garrisoned civilians skipped in every tier (focus, visible,
	/// frozen; a cached team focus that is one counts as none) and no hunt; if that finds a target, a garrisoned civilian the seat sees that blocks the push line (within
	/// TeamLeadCivilianBlockCells of home to target) is taken first; if it finds nothing, the old pick runs unchanged (a garrisoned
	/// civilian may then be the target, and the hunt cell is allowed). Fog-honest: only seen actors and the frozen layer.
	/// Not covered: the crawl route (no crawl-route seam in this module); the push line covers the team's own path.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateTlCivilianLast;

		/// <summary>F1a: tl_civilian_last needs the team leader.</summary>
		internal bool TeamLeadCivilianLastOn => TeamLeadOn && Info.TeamLeadCivilianLast && !ablateTlCivilianLast.Off(Player, AblationIds.TeamLeadCivilianLast);

		/// <summary>True only during the first pass of a team pick: the pick tiers skip garrisoned civilian buildings.</summary>
		bool tlCivilianSkip;

		/// <summary>A civilian building an infantry garrison turns into the garrisoner's (static rules data, the same for every seat).</summary>
		static bool IsGarrisonCivilian(ActorInfo info) => info != null && info.HasTraitInfo<ChangeOwnerOnGarrisonerInfo>();

		bool TlCivilianSkipped(Actor a) => tlCivilianSkip && IsGarrisonCivilian(a.Info);

		bool TlCivilianSkipped(FrozenActor fa) => tlCivilianSkip && IsGarrisonCivilian(fa.Info);

		/// <summary>
		/// The leader's pick of the order target (publish, rally and engaged retarget). Off: the old pick (<see cref="TeamLeadPickTarget"/>).
		/// On: civilians last, blockers first (see the class summary). In the first pass FinishHuntCell gives no hunt cell.
		/// </summary>
		bool TeamLeadPickOrderTarget(WPos from, int now, out WPos target, out uint actorId)
		{
			if (!TeamLeadCivilianLastOn)
				return TeamLeadPickTarget(from, now, out target, out actorId);

			bool found;
			tlCivilianSkip = true;
			try
			{
				found = TeamLeadPickTarget(from, now, out target, out actorId);
			}
			finally
			{
				tlCivilianSkip = false;
			}

			if (!found)
			{
				// Nothing else known: the old pick, hunt included (a garrisoned civilian may be the target now).
				found = TeamLeadPickTarget(from, now, out target, out actorId);
				if (found && actorId != 0 && World.GetActorById(actorId) is { } only && IsGarrisonCivilian(only.Info))
					TlCivilianLog("only_target", actorId);

				return found;
			}

			var blocking = TeamLeadBlockingCivilian(AggTeamHomePos(), target);
			if (blocking != null)
			{
				TlCivilianLog("blocks_push", blocking.ActorID);
				target = blocking.CenterPosition;
				actorId = blocking.ActorID;
			}

			return true;
		}

		/// <summary>The garrisoned civilian building the seat sees now that blocks the line from <paramref name="home"/> to <paramref name="target"/>, or null.</summary>
		Actor TeamLeadBlockingCivilian(WPos home, WPos target)
		{
			var seen = new List<Actor>();
			foreach (var a in EnemyCandidates(EffectiveMainTarget()))
				if (!a.IsDead && a.IsInWorld && IsGarrisonCivilian(a.Info) && IsNotHiddenUnit(a))
					seen.Add(a);

			if (seen.Count == 0)
				return null;

			var candidates = seen.Select(a => (a.ActorID, a.CenterPosition)).ToList();
			var pick = TeamLeadCivilian.PickBlocking(home, target, candidates, System.Math.Clamp(Info.TeamLeadCivilianBlockCells, 2, 15));
			return pick < 0 ? null : seen[pick];
		}

		/// <summary>A team focus id (seen now or remembered) is a garrisoned civilian building.</summary>
		bool IsGarrisonCivilianId(uint id)
		{
			if (id == 0)
				return false;

			var actor = World.GetActorById(id);
			if (actor != null)
				return IsGarrisonCivilian(actor.Info);

			return IsGarrisonCivilian(Player.FrozenActorLayer?.FromID(id)?.Info);
		}

		/// <summary>
		/// The known enemy buildings for the team focus refresh. Fable FIX (R_ARMY_BLOB_01_F1A_6422D130_01 F1): the focus is cached for every reader, so its
		/// refresh never depends on the pick pass. Row on: civilian-last itself - garrisoned civilians are dropped while any other enemy building is known,
		/// else they stay (the only known target). Row off: the old scan.
		/// </summary>
		Dictionary<Player, List<(uint Id, WPos Pos)>> TeamLeadFocusKnown()
		{
			var saved = tlCivilianSkip;
			tlCivilianSkip = false;
			try
			{
				var known = TeamLeadKnownBuildings();
				if (!TeamLeadCivilianLastOn)
					return known;

				return TeamLeadCivilian.CivilianLast(known, IsGarrisonCivilianId);
			}
			finally
			{
				tlCivilianSkip = saved;
			}
		}

		void TlCivilianLog(string reason, uint actorId)
		{
			if (!DecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tl_civilian")
				.Str("reason", reason)
				.Long("target", actorId));
		}

		// ---- F1b (row tl_push_progress): the rally is out of the own base, and a pushed blob that stops advancing is re-planned ----

		AblationLatch ablateTlPushProgress;

		/// <summary>F1b: tl_push_progress needs the team leader.</summary>
		internal bool TeamLeadPushProgressOn => TeamLeadOn && Info.TeamLeadPushProgress && !ablateTlPushProgress.Off(Player, AblationIds.TeamLeadPushProgress);

		/// <summary>
		/// F1b: a new order rally inside the allied base moves toward the target until it is clear of every allied building (walls excluded), snapped to a
		/// legal cell the leader's ground sample can reach; no legal reachable cell = the old rally. A target inside the base (a defence) keeps the rally.
		/// </summary>
		WPos TeamLeadRallyOutOfBase(WPos rally, WPos target)
		{
			var buildings = new List<WPos>();
			foreach (var a in World.ActorsHavingTrait<Building>())
				if (a.IsInWorld && !a.IsDead && a.Owner != null && (a.Owner == Player || Player.RelationshipWith(a.Owner) == PlayerRelationship.Ally)
					&& !a.Info.HasTraitInfo<LineBuildInfo>())
					buildings.Add(a.CenterPosition);

			var moved = TeamLeadPush.RallyOutOfBase(rally, target, buildings, System.Math.Clamp(Info.TeamLeadRallyBaseClearCells, 2, 30), Info.TeamLeadRallyBaseMaxPercent);
			if (moved == rally)
				return rally;

			var map = World.Map;
			var sample = TeamLeadPincerSample();
			var mobile = sample?.TraitOrDefault<Mobile>();
			// Code Monkey FIX (F1b 2d59e4487): no ground sample = the moved point cannot be checked; an unchecked point is never the rally.
			if (mobile == null)
				return rally;

			bool Legal(CPos c) => map.Contains(c) && mobile.Locomotor.MovementCostForCell(c) != PathGraph.MovementCostForUnreachableCell;
			var cell = mobile.NearestCell(map.CellContaining(moved), Legal, 1, 5);
			if (!Legal(cell) || !World.WorldActor.Trait<IPathFinder>().PathExistsForLocomotor(mobile.Locomotor, sample.Location, cell))
				return rally;

			moved = map.CenterOfCell(cell);
			TlPushLog("rally_out_of_base", 0, (moved - rally).HorizontalLength / 1024);
			return moved;
		}

		/// <summary>F1b, every squad pass of a pushed squad: its nearest unit's distance to the order target feeds the shared progress track; a fight counts as progress.</summary>
		void TeamLeadNotePushProgress(SquadCA s, TeamLeadOrder order, bool fighting)
		{
			var best = int.MaxValue;
			foreach (var u in s.Units)
			{
				if (u.Actor == null || u.Actor.IsDead || !u.Actor.IsInWorld)
					continue;

				var d = (u.Actor.CenterPosition - order.Target).HorizontalLength;
				if (d < best)
					best = d;
			}

			if (best != int.MaxValue)
				TeamLeadPush.Note(order, best, fighting, World.WorldTick, Info.TeamLeadPushStepCells);
		}

		/// <summary>F1b, order upkeep: the pushed persistent order made no progress in the stall window. The caller closes it (done_stalled); the leader re-plans.</summary>
		bool TeamLeadPushStalled(TeamLeadOrder order, int now)
		{
			if (!TeamLeadPushProgressOn || !TeamLeadPush.Stalled(now, order.PushTick, order.PushProgressTick, Info.TeamLeadPushStallTicks))
				return false;

			TlPushLog("stalled", order.Seq, now - System.Math.Max(order.PushTick, order.PushProgressTick));
			return true;
		}

		void TlPushLog(string reason, int seq, int amount)
		{
			if (!DecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tl_push_progress")
				.Str("reason", reason)
				.Int("seq", seq)
				.Int("amount", amount));
		}

		// ---- F1c (row tl_blob_all): every quiet squad joins the blob before it engages ----

		AblationLatch ablateTlBlobAll;

		/// <summary>F1c: tl_blob_all needs the team leader.</summary>
		internal bool TeamLeadBlobAllOn => TeamLeadOn && Info.TeamLeadBlobAll && !ablateTlBlobAll.Off(Player, AblationIds.TeamLeadBlobAll);

		TeamLeadRaiderTable teamLeadRaiderTable;
		IBotLearnedKnobs teamLeadRaiderKnobs;
		bool teamLeadRaiderKnobsLooked;

		/// <summary>
		/// F1c: the raid/blob split of this seat. Fable FIX F3: both numbers are learned values (registry tl.raider_blob_pct rank 97, tl.raider_idle_ticks rank 98),
		/// read once per game through IBotLearnedKnobs with the yaml as the prior and the registry bounds.
		/// </summary>
		internal TeamLeadRaiderTable TeamLeadRaiderParameters => teamLeadRaiderTable ??= new TeamLeadRaiderTable(
			TeamLeadRaiderKnob(TeamLeadRaiderTable.BlobPercentKey, Info.TeamLeadRaiderBlobPercent, 0, 100),
			TeamLeadRaiderKnob(TeamLeadRaiderTable.IdleKey, Info.TeamLeadRaiderIdleTicks, TeamLeadRaiderTable.MinIdleTicks, TeamLeadRaiderTable.MaxIdleTicks));

		int TeamLeadRaiderKnob(string key, int prior, int min, int max)
		{
			if (!teamLeadRaiderKnobsLooked)
			{
				teamLeadRaiderKnobsLooked = true;
				teamLeadRaiderKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			return RefineryLearn.Resolve(teamLeadRaiderKnobs, key, prior, min, max);
		}

		/// <summary>
		/// F1c: a guerrilla squad with no job of its own (not the breaker or a liveness squad, not hunting, not defending) that has sat idle with NO TARGET for the
		/// learned idle window: a new squad gets its first own pick first (Fable FIX F1), so a raid that can pick a target raids. Updates the squad's no-job clock on
		/// every pass. Guerrilla only: a harass squad idles in its own state and is never taken. A pressure-held squad never gets here (TeamLeadPrepare answers it first).
		/// </summary>
		bool TeamLeadQuietRaider(SquadCA s, int now)
		{
			if (!s.IsValid || s.Type != SquadCAType.Guerrilla || s.IsHunting
				|| ReferenceEquals(s, stalemateSquad) || s.M13Response || ReferenceEquals(s, m13IntentSquad) || ReferenceEquals(s, m13ResponseSquad))
			{
				s.TlNoJobSinceTick = -1;
				return false;
			}

			var idleNoTarget = AggTeamIsQuietState(s.FuzzyStateMachine?.CurrentState) && !AggTeamSquadDefends(s) && !s.IsTargetValid;
			s.TlNoJobSinceTick = TeamLeadRaider.NoJobSince(s.TlNoJobSinceTick, idleNoTarget, now);
			return TeamLeadRaider.HasNoJob(s.TlNoJobSinceTick, now, TeamLeadRaiderParameters.IdleTicks);
		}

		/// <summary>F1c: the raid/blob split allows this raider into the gathering blob (the seat's guerrilla units already gathering plus this squad, within the learned share).</summary>
		bool TeamLeadRaiderShareAllows(SquadCA s)
		{
			var total = 0;
			var joined = 0;
			foreach (var q in Squads)
			{
				if (!q.IsValid || q.Type != SquadCAType.Guerrilla)
					continue;

				total += q.Units.Count;
				if (!ReferenceEquals(q, s) && q.FuzzyStateMachine?.CurrentState is TeamLeadGatherStateCA)
					joined += q.Units.Count;
			}

			return TeamLeadRaider.ShareAllows(joined, s.Units.Count, total, TeamLeadRaiderParameters.BlobPct);
		}

		// ---- F1d (row tl_engage_line): the blob engages only above the engage line against the enemy it observes ----

		AblationLatch ablateTlEngageLine;
		int teamLeadEngageLine = -1;
		int teamLeadEngageLogTick = -1000;

		/// <summary>
		/// F1d: tl_engage_line needs the team leader and the arrived bar (tl_bar_arrived_only with WAVE-MIN active): only then does the bar timeout push a held blob
		/// (TeamLeadBarTimeoutPush). Without it a held blob would be dissolved (below_bar / gather_cap) and re-gathered forever, so the line is off (Fable review F1).
		/// </summary>
		internal bool TeamLeadEngageLineOn => TeamLeadOn && Info.TeamLeadEngageLine && TeamLeadArrivedBarOn && !ablateTlEngageLine.Off(Player, AblationIds.TeamLeadEngageLine);

		/// <summary>F1d: the engage line of this seat, per mille, read once per game: the learned value (S11: the one knob army.engage_line_permille, rank 101) with the tier line as the prior; 0 = no tier line (inert).</summary>
		int TeamLeadEngageLinePermille()
		{
			if (teamLeadEngageLine >= 0)
				return teamLeadEngageLine;

			var tier = EngageQuote.TierLinePermille(botLimits != null ? botLimits.Info.RoleMixUnnamedTotalPct : -1);
			if (tier <= 0)
				return teamLeadEngageLine = 0;

			// The same lazy IBotLearnedKnobs lookup as the F1c raider values (RefineryLearn.Resolve, the yaml/tier value as the prior, the registry bounds).
			return teamLeadEngageLine = TeamLeadRaiderKnob(EngageQuote.LineKnob, tier, EngageQuote.MinLine, EngageQuote.MaxLine);
		}

		/// <summary>
		/// F1d: the enemy this seat observes at the order target. Fog-honest: the armed enemy actors it sees NOW within TeamLeadEngageScanCells (unit cost), or the merged
		/// threat grid at the target cell (what it saw or remembers there), whichever is larger (the grid and the scan see the same enemy, so they are not added).
		/// </summary>
		long TeamLeadObservedEnemyAt(WPos target)
		{
			long seen = 0, seenMobile = 0, seenStatic = 0;
			var split = FightQuoteOneOn; // E4-b: the seen sum is split by the defence test only when the switch is on
			foreach (var a in World.FindActorsInCircle(target, WDist.FromCells(System.Math.Clamp(Info.TeamLeadEngageScanCells, 2, 30))))
			{
				// Visibility is tested before anything else of the actor is read (as RaidRequired; Fable review N1).
				if (a.IsDead || !a.IsInWorld || !a.CanBeViewedByPlayer(Player) || a.Owner == null || Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy
					|| !a.Info.HasTraitInfo<AttackBaseInfo>())
					continue;

				if (DisguiseFools(a, Player.PlayerActor))
					continue;

				var cost = a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				seen += cost;
				if (split)
				{
					if (SeenIsDefence(a))
						seenStatic += cost;
					else
						seenMobile += cost;
				}
			}

			if (split)
				return FightQuoteAt(target, seenMobile, seenStatic);

			var remembered = threatProviders == null ? 0 : System.Math.Max(0, threatProviders.MergedThreatAt(World.Map.CellContaining(target)));
			return EngageQuote.Enemy(seen, remembered);
		}

		/// <summary>
		/// F1d, inside the push bar (TeamLeadPushHeld): the push that passed the bars waits while the arrived blob is below the engage line against the observed enemy at
		/// the target. True = hold (the caller records the hold and HoldPush starts the bar clock, so the bar timeout and the dissolve still bound the wait). An all-in
		/// order never waits.
		/// </summary>
		bool TeamLeadEngageHeld(TeamLeadOrder order, long blobValue, int now)
		{
			if (!TeamLeadEngageLineOn || order.AllIn)
				return false;

			var line = TeamLeadEngageLinePermille();
			var enemy = line > 0 ? TeamLeadObservedEnemyAt(order.Target) : 0;
#if CAMEO_DEV_LOGGING
			// SIG-FIGHT-01 (DEV): what this test read, for the outcome credit of the line. Observation only.
			FightAccept(order, blobValue, enemy, line);
#endif
			if (EngageQuote.Engage(blobValue, enemy, line))
				return false;

			if (DecisionLogOn && now - teamLeadEngageLogTick >= 250)
			{
				teamLeadEngageLogTick = now;
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
					.Int("seat", DecisionSeat)
					.Str("topic", "tl_engage_line")
					.Str("reason", "below_line")
					.Int("seq", order.Seq)
					.Long("blob", blobValue)
					.Long("enemy", enemy)
					.Long("need", EngageQuote.Needed(enemy, line))
					.Int("line", line));
			}

			return true;
		}
	}
}
