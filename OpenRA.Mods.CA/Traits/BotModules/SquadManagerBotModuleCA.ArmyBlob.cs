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
	}
}
