#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		IBotBunkerCrewProvider bunkerCrewReservation;
		bool bunkerCrewReservationRead;

		bool HeroReservedForBunker(Actor actor)
		{
			if (actor == null || BotBunkerRule.SeatTag(actor.Info) == null)
				return false;

			if (!bunkerCrewReservationRead)
			{
				bunkerCrewReservationRead = true;
				bunkerCrewReservation = Player.PlayerActor.TraitsImplementing<IBotBunkerCrewProvider>().FirstOrDefault();
			}

			return bunkerCrewReservation?.ReservesHero(actor) == true;
		}

		bool BunkerHeroSquadEngaged(SquadCA squad) =>
			AggressionPolicyCA.IsEngagedState(squad.FuzzyStateMachine?.CurrentState);

		public bool IsBunkerHeroAttacking(Actor actor) =>
			Squads.Any(s => BunkerHeroSquadEngaged(s) && s.Units.Any(u => u.Actor == actor));

		public bool CanSpareBunkerCrew(Actor actor) =>
			actor.IsIdle && BotUnitLeases.Of(Player)?.LeaseOf(actor) is { Owner: LeaseOwner, Purpose: BotLeasePurpose.Idle };

		public bool TryTakeBunkerCrew(Actor actor, string receiver, int durationTicks, bool hero)
		{
			var leases = BotUnitLeases.Of(Player);
			var squad = Squads.FirstOrDefault(s => s.Units.Any(u => u.Actor == actor));
			if (squad != null && (!hero || BunkerHeroSquadEngaged(squad)))
				return false;

			if (leases?.LeaseOf(actor) is { } held)
			{
				if (held.Owner != LeaseOwner || leases.TransferLease(actor, held.Owner, held.Token,
					receiver, BotLeasePurpose.Garrison, durationTicks) == 0)
					return false;
			}
			else if (!BotMissionLease.Begin(leases, actor, receiver, BotLeasePurpose.Garrison, durationTicks))
				return false;

			if (squad != null)
			{
				RemoveFromSquad(squad, squad.Units.First(u => u.Actor == actor), keepLease: false);
				claimedBySquads.Remove(actor);
				RemovedByRefusal(actor);
			}

			return true;
		}
	}
}
