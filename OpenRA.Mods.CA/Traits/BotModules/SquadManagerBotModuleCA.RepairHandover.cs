#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REPAIR-USE-01 (B_04): the squad manager's side of the repair queue. Needs SQUAD-FIRE, which declares the two hooks.
	public partial class SquadManagerBotModuleCA
	{
		int repairSquadIndex;
		int repairSquadNextPass;

		// RepairDispatch holds the unit's lease already, so this is the hand-off the squad heartbeat makes for a unit another owner holds.
		internal void HandOverForRepair(SquadCA squad, UnitWposWrapper member)
		{
			var actor = member.Actor;
			RemoveFromSquad(squad, member, keepLease: false);
			activeUnits.Remove(actor);
			fireUnits.Remove(actor);
			LedgerHeartbeat("squad_handed_off_repair", actor);
			dutyMap.Remove(actor.ActorID);

			// A squad emptied by a hand-off is released, not lost.
			if (!squad.IsValid)
			{
				var verdict = AttemptVerdict(false, false, false, true, false);
				ResolveMissionAttempt(squad, verdict.Value.State, verdict.Value.Reason);
			}
		}

		// USER: heavily damaged units are really sent. One squad per tick, so a pass over many squads is spread out; the next pass
		// starts RoundEveryTicks after the last one began. Most damaged first; TryDispatch checks the squad share.
		void RepairSquadPass()
		{
			var tick = World.WorldTick;
			if (repairSquadIndex >= Squads.Count)
			{
				if (tick < repairSquadNextPass)
					return;

				repairSquadIndex = 0;
			}

			if (Squads.Count == 0 || !RepairDispatch.IsRegistered(Player))
				return;

			if (repairSquadIndex == 0)
				repairSquadNextPass = tick + RepairDispatch.RoundEveryTicks;

			var squad = Squads[repairSquadIndex++];
			var left = Math.Min(RepairDispatch.MaxSquadSendsPerPass, RepairDispatch.ShareLeft(squad, Player));
			if (left <= 0)
				return;

			var percent = RepairDispatch.SquadHealthPercent(Player);
			var damaged = squad.Units.Select(w => w.Actor)
				.Where(a => a != null && !a.IsDead && a.IsInWorld && RepairDispatch.IsBadlyDamaged(a, percent))
				.OrderBy(RepairHealthPerMille).ThenBy(a => a.ActorID).ToList();

			foreach (var actor in damaged)
			{
				if (left <= 0)
					return;

				if (DutyMayTake(DutyTakeSite.Repair, ArmyDuty.Idle, false, DutyHold.NoSeq, actor, nameof(RepairSquadPass))
					&& RepairDispatch.TryDispatch(squad, actor))
					left--;
			}
		}

		static int RepairHealthPerMille(Actor actor)
		{
			var health = actor.TraitOrDefault<IHealth>();
			return health == null || health.MaxHP <= 0 ? int.MaxValue : (int)(health.HP * 1000L / health.MaxHP);
		}

		// SQUAD-FIRE hook: a hit on a unit that holds a Repair lease.
		partial void NoteFireRepairHit(Actor unit)
		{
			RepairDispatch.NoteHit(unit);
		}

		// SQUAD-FIRE hook: a damaged responder that falls back may go to repair. The response itself gives its unit up here, so the duty rule is
		// not asked: it would refuse every fire responder. Defenders never become responders (FireEligible). TryDispatch applies the
		// learned percent and the squad share. false = the response's own retreat.
		partial void TryFireRepairDispatch(SquadCA squad, Actor unit, ref bool dispatched)
		{
			dispatched = RepairDispatch.TryDispatch(squad, unit);
		}
	}
}
