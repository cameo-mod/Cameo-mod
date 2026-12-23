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
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PUSHBAR-RCA-01 (row sq_guard_lend; V08D 6v6 scored 0 team_push, 3 team_order, 2 team_cancel no_reports): the seats' home guards (Protection squads) held 56 to 126 of the team's
	// units, the pool and the quiet wave squads 3 to 16, so a team order found at most 3 joinable pool units per seat (the join floor) and was cancelled for no reports after 500 ticks,
	// before its 1500-tick gather window could push. A QUIET guard lends its spare units to the open order. Read only behind the one launcher (SquadPipeline02Enabled), and with
	// ArmyGuardLendPercent 0 or the DEV row off nothing here runs: the guard never lends and the idle army does not count it.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateSqGuardLend;

		// The units the quiet guard would lend now (filled by ArmyGuardPick; reused, never allocated per pass).
		readonly List<UnitWposWrapper> armyGuardLend = new();

		// The order (Seq) this seat's guard has lent to: ONE lend per order (CM review of 145bed0e: the join pass repeats until the seat has joined, and a share of the CURRENT guard
		// each pass would drain it to the join floor). The lent units form the seat's squad; if the order is cancelled the squad is dismissed to the pool, which the ally defence drafts
		// back into the guard. -1 = none yet.
		int armyGuardLentSeq = -1;

		bool ArmyGuardLentFor(TeamLeadOrder order) => order != null && order.Seq == armyGuardLentSeq;

		/// <summary>PUSHBAR-RCA-01 (row sq_guard_lend; needs the one launcher): a quiet home guard lends its spare units to the open order and they count in the idle army.</summary>
		internal bool ArmyGuardLendOn => ArmyLaunchArbiterOn && Info.ArmyGuardLendPercent > 0 && !ablateSqGuardLend.Off(Player, AblationIds.SqGuardLend);

		// The seat's quiet home guard and what it would lend now (armyGuardLend). False = nothing to lend. No enemy scan: the guard's own state sets its target for every enemy near it,
		// so a guard with no target is a guard with nothing to fight (the leader's blob count runs this on every team check).
		bool ArmyGuardPick(out SquadCA guard)
		{
			armyGuardLend.Clear();
			guard = GetSquadOfType(SquadCAType.Protection);
			if (guard == null || !guard.IsValid || ReferenceEquals(guard, m13ResponseSquad) || ReferenceEquals(guard, m13IntentSquad)
				|| guard.FuzzyStateMachine?.CurrentState is not (UnitsForProtectionIdleState or UnitsForProtectionAttackState))
				return false;

			var threatened = threatPredictionProviders != null && threatPredictionProviders.Any(p => p.PerceivedBaseThreat || p.PredictedThreats.Count > 0);
			// ATTACK-POOL-01 (USER games of 2026-12-22: the guard was quiet in 2 of about 300 plan rows of a 1v1, so it never lent and the leader's pool read empty): a guard on a
			// task keeps the first `keep` units, enough to cover the threat it faces, and only the rest can be lent. Row off, a home emergency or a held rally: every unit stays.
			var keep = 0;
			if (!GuardLend.Quiet(guard.IsTargetValid, TryGetProtectionRally(out _), SelectProtectionRequest() != null, threatened)
				&& !ArmyGuardSizedKeep(guard, out keep))
				return false;

			var baseRadius = (long)Info.MaxBaseRadius * Info.MaxBaseRadius;
			var index = 0;
			foreach (var u in guard.Units)
			{
				if (index++ < keep)
					continue;

				if (TeamLeadJoinable(u) && (u.Actor.Location - initialBaseCenter).LengthSquared <= baseRadius)
					armyGuardLend.Add(u);
			}

			var lend = GuardLend.Units(guard.Units.Count, armyGuardLend.Count, Info.ArmyGuardLendPercent, Info.TeamLeadJoinMinUnits);

			// LATEPUSH-01 P1 (rows lp_age_min, lp_commit): notes the guard units above the floor for the team's eligible army and, with lp_commit on, replaces the fixed share by what the commit fraction needs. Unchanged with both rows off.
			lend = LatePushLend(guard, lend);

			// ARMY-BLOB-01 F1c (tl_blob_all): a quiet guard sends every joinable unit at the base; the guard floor below keeps the learned minimum home (never without the floor).
			if (TeamLeadBlobAllOn && GuardFloorOn)
				lend = armyGuardLend.Count;

			// CONSOLIDATE-03 P7 (b) row sq_guard_floor: the guard keeps its learned minimum and only the units above it can be lent. Outside an all-in the row only narrows the ordinary share. During an open all-in the whole
			// quiet guard may go (floor 0 unless the own core is under attack), so the row is asked before a zero is rejected: the ordinary share may miss the join minimum while the whole guard meets it.
			if (GuardFloorOn)
				lend = GuardFloorLend(guard, lend);

			if (lend <= 0)
			{
				armyGuardLend.Clear();
				return false;
			}

			armyGuardLend.RemoveRange(lend, armyGuardLend.Count - lend);
			return true;
		}

		// ATTACK-POOL-01: the unit values of the guard in squad order (reused, never allocated per pass).
		readonly List<int> armyGuardValues = new();

		// ATTACK-POOL-01: how many units a guard on a task keeps. False = it keeps all of them (row off, no urgency provider, a home emergency, a held rally, or the need is not covered).
		// No scan: the threat is the provider's last snapshot (enemy value seen at home), the predicted attacks and the guard's own visible target.
		bool ArmyGuardSizedKeep(SquadCA guard, out int keep)
		{
			keep = 0;
			var urgency = StalemateUrgency;
			if (!Info.ArmyGuardSizedHoldEnabled || urgency == null || !GuardLend.SizedHold(urgency.StalemateHomeEmergency, TryGetProtectionRally(out _)))
				return false;

			var threat = urgency.StalemateHomeThreatValue;
			if (threatPredictionProviders != null)
				foreach (var p in threatPredictionProviders)
					foreach (var t in p.PredictedThreats)
						threat += t.Value;

			if (guard.IsTargetValid && guard.IsTargetVisible && guard.TargetActor != null)
				threat += UnitValue(guard.TargetActor);

			var need = GuardLend.HoldNeed(threat, urgency.StalemateHomeDefenceValue, Info.ArbiterDefendMarginPercent, SelectProtectionRequest()?.Value ?? 0);
			armyGuardValues.Clear();
			foreach (var u in guard.Units)
				armyGuardValues.Add(UnitValue(u.Actor));

			keep = GuardLend.KeepUnits(armyGuardValues, need);
			return keep < armyGuardValues.Count;
		}

		// The member's idle army (TeamLeadBlob) counts what its quiet guard would lend, so the leader can publish the order the join below then fills. Once the guard has lent to
		// the open order nothing more is counted (it lends once; the lent units are in the pool or the squad).
		void ArmyGuardBlob(ref int units, ref long value)
		{
			GuardLendWhy(SelectProtectionRequest(), TeamLeadOpenOrder()); // TEAM-REPUSH-01, DEV only: the clause that keeps the guard's units out of the blob (reads only)

			if (!ArmyGuardLendOn || ArmyGuardLentFor(TeamLeadOpenOrder()) || !ArmyGuardPick(out _))
				return;

			foreach (var u in armyGuardLend)
			{
				units++;
				value += UnitValue(u.Actor);
			}
		}

		// TeamLeadJoin, for an order that has not pushed: the quiet guard hands its spare units to the pool first, so the join bars see them and the squad forms on this very pass
		// (a squad that gathers for the order is kept from the ally defence by TeamLeadKeepsSquad).
		void ArmyGuardLendTo(TeamLeadOrder order)
		{
			if (!ArmyGuardLendOn || order.Pushed || ArmyGuardLentFor(order) || !ArmyGuardPick(out var guard))
				return;

			armyGuardLentSeq = order.Seq;
			foreach (var u in armyGuardLend)
			{
				RemoveFromSquad(guard, u, keepLease: true);
				unitsHangingAroundTheBase.Add(u);
				LedgerLend(nameof(ArmyGuardLendTo), "guard_lend_to_order", new[] { u.Actor });

				// ARMY-ONE-ISSUER-01 B1 N2 (sq_rank_enforce): the lent unit holds GuardLend for this order until the order's merge claims it.
				DutyMapLend(order.Seq, u.Actor);
			}

			foreach (var n in notifyIdleBaseUnits)
				n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);

			if (DiagnosticWriter != null)
				DiagnosticTeamEvent("army_guard_lend", "seq=" + order.Seq + " units=" + armyGuardLend.Count + " guard=" + guard.Units.Count);
		}
	}
}
