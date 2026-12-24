#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits.BotModules.Squads;
#endif

namespace OpenRA.Mods.CA.Traits
{
	// TEAM-REPUSH-01 step 2 (a), DEV logging only, no behaviour change: one decision row "guard_lend_why" that names the clause of ArmyGuardPick / ArmyGuardSizedKeep
	// which keeps the home guard's units out of the seat's idle army (6v6 of 2026-12-22: 58-96 percent of all units sat in the Protection squad and the team blob
	// read 0-7 units for 22,000 ticks; no row said why). The clause is derived again here from the same inputs, in the same order, with reads only: no unit is
	// taken, no lease is claimed, no enemy scan. The two reads with an order or request in their name are made by the caller, as arguments
	// (a Conditional call drops its arguments in Release). The share, the late-push plan and the guard floor are reported as numbers, not re-run.
	public partial class SquadManagerBotModuleCA
	{
#if CAMEO_DEV_LOGGING
		const int GuardLendWhyEvalTicks = 300;
		const int GuardLendWhyHeartbeatTicks = 600;
		const int GuardLendWhyMaxRows = 600;
		int guardLendWhyEvalTick = -GuardLendWhyEvalTicks;
		int guardLendWhyRowTick;
		int guardLendWhyRows;
		string guardLendWhyLast;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void GuardLendWhy(BotProtectionRequest? request, TeamLeadOrder open)
		{
#if CAMEO_DEV_LOGGING
			var now = World.WorldTick;
			if (!DecisionLogOn || guardLendWhyRows >= GuardLendWhyMaxRows || now - guardLendWhyEvalTick < GuardLendWhyEvalTicks)
				return;

			guardLendWhyEvalTick = now;
			var guard = GetSquadOfType(SquadCAType.Protection);
			var count = guard != null && guard.IsValid ? guard.Units.Count : 0;
			var state = guard?.FuzzyStateMachine?.CurrentState;
			var rally = TryGetProtectionRally(out _);
			var urgency = StalemateUrgency;
			var emergency = urgency != null && urgency.StalemateHomeEmergency;
			long threatHome = urgency?.StalemateHomeThreatValue ?? 0;
			long threatPredicted = 0;
			var perceived = false;
			var predicted = false;
			if (threatPredictionProviders != null)
				foreach (var p in threatPredictionProviders)
				{
					perceived |= p.PerceivedBaseThreat;
					foreach (var t in p.PredictedThreats)
					{
						predicted = true;
							threatPredicted += t.Value;
					}
				}

			var hasTarget = guard != null && guard.IsTargetValid;
			long threatTarget = hasTarget && guard.IsTargetVisible && guard.TargetActor != null ? UnitValue(guard.TargetActor) : 0;
			long defence = urgency?.StalemateHomeDefenceValue ?? 0;
			var need = GuardLend.HoldNeed(threatHome + threatPredicted + threatTarget, defence, Info.ArbiterDefendMarginPercent, request?.Value ?? 0);
			var quiet = GuardLend.Quiet(hasTarget, rally, request != null, perceived || predicted);

			var keep = 0;
			var lendable = 0;
			var outside = 0;
			var notJoinable = 0;
			long guardValue = 0;
			string why;
			if (!ArmyGuardLendOn)
				why = "lend_off";
			else if (ArmyGuardLentFor(open))
				why = "lent_this_order";
			else if (count <= 0)
				why = "no_guard";
			else if (ReferenceEquals(guard, m13ResponseSquad) || ReferenceEquals(guard, m13IntentSquad))
				why = "liveness_squad";
			else if (state is not (UnitsForProtectionIdleState or UnitsForProtectionAttackState))
				why = "state";
			else if (!quiet && !Info.ArmyGuardSizedHoldEnabled)
				why = "sized_hold_off";
			else if (!quiet && urgency == null)
				why = "no_urgency";
			else if (!quiet && emergency)
				why = "emergency";
			else if (!quiet && rally)
				why = "rally_held";
			else
			{
				// the same walk as ArmyGuardSizedKeep (squad order) and the lend list of ArmyGuardPick
				long kept = 0;
				var baseRadius = (long)Info.MaxBaseRadius * Info.MaxBaseRadius;
				var covered = quiet || need <= 0;
				foreach (var u in guard.Units)
				{
					var value = UnitValue(u.Actor);
					guardValue += value;
					if (!covered)
					{
						keep++;
						kept += System.Math.Max(0, value);
						covered = kept >= need;
						continue;
					}

					if (!TeamLeadJoinableRead(u))
						notJoinable++;
					else if ((u.Actor.Location - initialBaseCenter).LengthSquared > baseRadius)
						outside++;
					else
						lendable++;
				}

				why = !covered || keep >= count ? "need_not_covered"
					: lendable > 0 ? "lendable"
					: outside > 0 ? "none_at_home" : "not_joinable";
			}

			if (why == guardLendWhyLast && now - guardLendWhyRowTick < GuardLendWhyHeartbeatTicks)
				return;

			guardLendWhyLast = why;
			guardLendWhyRowTick = now;
			guardLendWhyRows++;
			var allIn = open is { AllIn: true };
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "guard_lend_why")
				.Str("reason", why)
				.Str("state", state?.GetType().Name ?? "none")
				.Int("guard_units", count)
				.Long("guard_value", guardValue)
				.Int("quiet", quiet ? 1 : 0)
				.Int("has_target", hasTarget ? 1 : 0)
				.Int("rally_held", rally ? 1 : 0)
				.Int("emergency", emergency ? 1 : 0)
				.Int("perceived", perceived ? 1 : 0)
				.Long("threat_home", threatHome)
				.Long("threat_predicted", threatPredicted)
				.Long("threat_target", threatTarget)
				.Long("request_value", request?.Value ?? -1)
				.Long("home_defence", defence)
				.Int("margin_pct", Info.ArbiterDefendMarginPercent)
				.Long("need", need)
				.Int("keep", keep)
				.Int("lendable", lendable)
				.Int("outside_radius", outside)
				.Int("not_joinable", notJoinable)
				.Int("radius_cells", Info.MaxBaseRadius)
				.Int("share", GuardLend.Units(count, lendable, Info.ArmyGuardLendPercent, Info.TeamLeadJoinMinUnits))
				.Int("blob_all", TeamLeadBlobAllOn && GuardFloorOn ? 1 : 0)
				.Int("floor_units", GuardFloorOn ? GuardFloor.FloorUnits(count, GuardFloorParameters.FloorPct, allIn, CoreUnderAttackNow) : -1)
				.Int("floor_pct", GuardFloorOn ? GuardFloorParameters.FloorPct : -1)
				.Int("join_min", Info.TeamLeadJoinMinUnits));
#endif
		}
	}
}
