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
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("M2-e S3b-1 (switch row squad_remove_drain): a unit that leaves a squad for the pool keeps its squad lease for the drain window (renewed to it, expires on its own). Off = released at once, as before.")]
		public readonly bool SquadRemoveDrain = false;
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateSquadRemoveDrain;

		// The units whose removal from a squad is running as a drain keep. Only set inside RemoveFromSquad; the door reads it while Left runs.
		readonly HashSet<Actor> drainingUnits = new();

		bool SquadRemoveDrainOn() => Info.SquadRemoveDrain && !ablateSquadRemoveDrain.Off(Player, AblationIds.SquadRemoveDrain);

		// The door's drain-keep question: true only while RemoveFromSquad is removing this unit on a keep.
		bool SquadDrainKeeps(Actor actor) => drainingUnits.Contains(actor);

		/// <summary>
		/// M2-e S3b-1: the one remove function for a squad membership removal that goes to the pool or to the heartbeat hand-off.
		/// keepLease = true is a drain keep: when the row is on, the door is on and this manager holds the unit's squad lease, the lease is
		/// renewed to the drain window (LeaseHeartbeatTicks) before the removal, and the door does not release it on the way out; it
		/// expires on its own. Returns true when the lease was kept (the caller then skips its explicit release). Otherwise a plain removal.
		/// The keep needs a squad lease this manager already holds (claimedBySquads): Renew would otherwise claim a unit with no lease, or replace
		/// an Idle lease with a squad lease, and that squad lease would then outlive the membership with no set tracking it. Such a unit gets a plain
		/// removal and false. Where the caller claims Idle at once (PressureDirector), the kept lease lives zero ticks: the same owner's Idle claim
		/// replaces it. Not for a removal inside SquadLeaseDoor.Move: there the exit is still released at the end of the move (N1).
		/// </summary>
		internal bool RemoveFromSquad(SquadCA squad, UnitWposWrapper unit, bool keepLease)
		{
			var actor = unit.Actor;
			var leases = BotUnitLeases.Of(Player);
			if (!keepLease || actor == null || leases == null || squadLeaseDoor == null || !SquadRemoveDrainOn()
				|| !claimedBySquads.Contains(actor)
				|| !BotMissionLease.Renew(leases, actor, LeaseOwner, BotLeasePurpose.Squad, LeaseHeartbeatTicks()))
			{
				squad.Units.Remove(unit);
				return false;
			}

			drainingUnits.Add(actor);
			try
			{
				squad.Units.Remove(unit);
			}
			finally
			{
				drainingUnits.Remove(actor);
			}

			return true;
		}

		// M2-e S3b-2: one unit of a disband. A held unit keeps its squad lease through the drain window when the keep takes; otherwise its lease
		// ends here, as the disband's first loop ends every other unit's. A unit the squad never held has no lease to end (the first loop handled it).
		void DisbandRemove(SquadCA squad, UnitWposWrapper unit)
		{
			var leases = BotUnitLeases.Of(Player);
			var kept = RemoveFromSquad(squad, unit, keepLease: true);
			// The EndOwned below lives in this partial (RemoveFromSquad.cs), not in SquadManagerBotModuleCA.cs, so the manager file keeps its count of 3 (BotSquadEndHeldTest).
			if (unit.Actor != null && claimedBySquads.Remove(unit.Actor) && !kept && leases != null)
				BotMissionLease.EndOwned(leases, unit.Actor, LeaseOwner, BotLeasePurpose.Squad);
		}
	}
}
