#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("PUSH-REINFORCE-01: while a pushed team order still has a living blob, the idle pool and the spare units of the quiet home guard join it below the bar for",
			"starting a wave, when blob and group together pass WAVE-MIN and the way to the blob is safe. The bar for starting a wave is unchanged.",
			"Needs the one launcher (SquadPipeline02Enabled). Default off; ablation row push_reinforce_01.")]
		public readonly bool PushReinforce = false;
	}


	// PUSH-REINFORCE-01 (Orchestrator 12-22, ALLIES_TERRAN_MATCH_FINDINGS e296dcee points 1-3). Fog-honest: the blob is the team's own reported squads, the route is judged with
	// the bot's remembered threat (PassesRiskGate), the guard's spare units are what ArmyGuardPick already computes from seen and predicted threat and the learned guard floor.
	// _02 (Workhorse FIX 99298416): the group is not launched through the attack-force launcher (its join gate sends a group below WAVE-MIN back to the pool). It becomes a squad of the
	// pushed order at once (TeamPushSeq) and goes on like a squad that re-engages, so it never walks to the rally and is never judged as a wave of its own.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablatePushReinforce;
		IBotLearnedKnobs pushReinforceKnobs;
		bool pushReinforceKnobsLooked;

		readonly List<CPos> pushReinforceCells = new();
		readonly List<UnitWposWrapper> pushReinforceTaken = new();

		// The squads this step formed for the open order. The remnant rule judges them by the order's living blob (PushReinforceCarries).
		readonly HashSet<SquadCA> pushReinforceSquads = new();
		PushJoin pushReinforceLast = PushJoin.NoBlob;
		int pushReinforceLastSeq = -1;

		bool PushReinforceOn => Info.PushReinforce && ArmyLaunchArbiterOn && !ablatePushReinforce.Off(Player, AblationIds.PushReinforce01);

		// The smallest group that may follow a running push. Its prior is the join floor of a team order, so no new number is set here.
		int PushReinforceMinUnits()
		{
			if (!pushReinforceKnobsLooked)
			{
				pushReinforceKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				pushReinforceKnobsLooked = true;
			}

			return RefineryLearn.Resolve(pushReinforceKnobs, PushReinforceCA.MinUnitsKnob, Info.TeamLeadJoinMinUnits, 2, 12);
		}

		// Where the group goes to: the centre of this seat's own squads on the order, else the order's target.
		CPos PushReinforceGoal(TeamLeadOrder order)
		{
			long x = 0, y = 0;
			var n = 0;
			foreach (var s in Squads)
			{
				if (!s.IsValid || s.Type != SquadCAType.Rush || s.TeamPushSeq != order.Seq)
					continue;

				foreach (var u in s.Units)
				{
					x += u.Actor.Location.X;
					y += u.Actor.Location.Y;
					n++;
				}
			}

			return n > 0 ? new CPos((int)(x / n), (int)(y / n)) : World.Map.CellContaining(order.Target);
		}

		/// <summary>
		/// The remnant rule (ArmyPrepare) for a squad this step formed: it goes on while the order's living blob, which counts it, passes the WAVE-MIN bars. Any other squad,
		/// and every squad with the row off, keeps the old rule (its own strength).
		/// </summary>
		bool PushReinforceCarries(SquadCA s, TeamLeadOrder order, int now)
		{
			// ATTACK-NET-PUBLISH-01: a squad of the wave that left on a lift goes on with the join floor after the push; a group formed later does not.
			if (AttackNetWaveCarries(s, order))
				return true;

			if (!PushReinforceOn || !pushReinforceSquads.Contains(s))
				return false;

			var (units, value) = order.EngagedTotals(now, 5 * Info.TeamLeadCheckTicks);
			return ArmyWaveMinGroup(units, value);
		}

		/// <summary>
		/// ArmyReinforce, first. True = a group was sent. False = nothing done here; the old paths (the one late-push reinforcement, the full WAVE-MIN group) run as before.
		/// An all-in order and a handed-over group keep their own rules.
		/// </summary>
		bool PushReinforceSend(IBot bot, TeamLeadOrder order, int now)
		{
			if (!PushReinforceOn || order.AllIn || now < initialAttackDelay || (teamLeadKey != null && order.HasHandover(teamLeadKey)))
				return false;

			pushReinforceSquads.RemoveWhere(s => !s.IsValid || s.TeamPushSeq != order.Seq);
			unitsHangingAroundTheBase.RemoveAll(u => unitCannotBeOrdered(u.Actor));
			var units = 0;
			long value = 0;
			foreach (var u in unitsHangingAroundTheBase)
			{
				if (!TeamLeadJoinableRead(u))
					continue;

				units++;
				value += UnitValue(u.Actor);
			}

			// The spare units of the quiet home guard (what it does not need for the threat it sees, above its learned floor). They are only counted here and moved after the verdict,
			// so a refused join never takes a unit out of the guard.
			SquadCA guard = null;
			var lend = 0;
			if (ArmyGuardLendOn && ArmyGuardPick(out guard))
				lend = armyGuardLend.Count;
			else
				armyGuardLend.Clear();

			foreach (var u in armyGuardLend)
				value += UnitValue(u.Actor);

			var (minUnits, minValue) = WaveMinActive ? WaveMinBars() : (0, 0);
			var (blobUnits, blobValue) = order.EngagedTotals(now, 5 * Info.TeamLeadCheckTicks);
			var group = value;
			var join = PushReinforceCA.Decide(units + lend, value, blobUnits, blobValue, PushReinforceMinUnits(), WaveMinCA.Limits(minUnits, minValue), minUnits, minValue,
				() =>
				{
					PushReinforceCA.LineCells(initialBaseCenter, PushReinforceGoal(order), pushReinforceCells);
					return PushReinforceCA.RouteSafe(pushReinforceCells, group, blobValue, PassesRiskGate);
				});

			var changed = join != pushReinforceLast || order.Seq != pushReinforceLastSeq;
			pushReinforceLast = join;
			pushReinforceLastSeq = order.Seq;
			if (join != PushJoin.Join)
			{
				armyGuardLend.Clear();
				if (changed && DiagnosticWriter != null)
					DiagnosticTeamEvent("push_reinforce", "seq=" + order.Seq + " why=" + PushReinforceCA.Reason(join) + " pool=" + units + " lend=" + lend + " value=" + value
						+ " blob=" + blobUnits + "/" + blobValue);
				return false;
			}

			// The guard's spare units come into the pool lent to this order (the calls of ArmyGuardLendTo) and are taken in the same pass below.
			for (var i = 0; i < lend; i++)
			{
				var u = armyGuardLend[i];
				RemoveFromSquad(guard, u, keepLease: true);
				unitsHangingAroundTheBase.Add(u);
				LedgerLend(nameof(PushReinforceSend), "guard_lend_to_push", new[] { u.Actor });
				DutyMapLend(order.Seq, u.Actor);
			}

			// The claim comes with the take (as in TeamLeadMergeIntoGatherSquad): a unit another module or a better duty holds by now is skipped.
			var taken = pushReinforceTaken;
			taken.Clear();
			for (var i = unitsHangingAroundTheBase.Count - 1; i >= 0; i--)
			{
				var u = unitsHangingAroundTheBase[i];
				if (!TeamLeadJoinableRead(u) || !DutyMayTake(DutyTakeSite.Pool, ArmyDuty.TeamPush, false, order.Seq, u.Actor, nameof(PushReinforceSend)) || !TeamLeadJoinable(u))
					continue;

				taken.Add(u);
				unitsHangingAroundTheBase.RemoveAt(i);
			}

			// A lent unit that was not taken goes back to the guard at once: nothing lent is left in the pool (Workhorse F2).
			for (var i = 0; i < lend; i++)
			{
				var u = armyGuardLend[i];
				if (taken.Contains(u) || !unitsHangingAroundTheBase.Remove(u))
					continue;

				guard.Units.Add(u);
				LedgerClaim(ArmyDuty.OwnBaseDefend, nameof(PushReinforceSend), "push_lend_back_to_guard", new[] { u.Actor });
				DutyMapClaim(ArmyDuty.OwnBaseDefend, DutyHold.NoSeq, false, u.Actor);
			}

			armyGuardLend.Clear();
			var sent = taken.Count;
			if (sent > 0)
			{
				// A squad of the pushed order from its first tick: it reports into the order's blob and follows the order's target; no gather state, no rally leg.
				var squad = RegisterNewSquad(bot, SquadCAType.Rush);
				squad.Units.AddRange(taken);
				squad.TeamPushSeq = order.Seq;
				pushReinforceSquads.Add(squad);
				LedgerClaim(ArmyDuty.TeamPush, nameof(PushReinforceSend), "push_reinforce_seq" + order.Seq, taken);
				DutyMapClaim(ArmyDuty.TeamPush, order.Seq, false, taken);
				ReconcileSquadLeases();
				if (ArmyFollowOrder(squad, order))
					squad.FuzzyStateMachine.ChangeState(squad, new GroundUnitsAttackMoveStateCA(), false);

				taken.Clear();
			}

			if (sent > 0 || lend > 0)
				foreach (var n in notifyIdleBaseUnits)
					n.UpdatedIdleBaseUnits(unitsHangingAroundTheBase);

			if (DiagnosticWriter != null)
				DiagnosticTeamEvent("push_reinforce", "seq=" + order.Seq + " why=join sent=" + sent + " pool=" + units + " lend=" + lend + " value=" + value
					+ " blob=" + blobUnits + "/" + blobValue + " left=" + unitsHangingAroundTheBase.Count);

			return sent > 0;
		}
	}
}
