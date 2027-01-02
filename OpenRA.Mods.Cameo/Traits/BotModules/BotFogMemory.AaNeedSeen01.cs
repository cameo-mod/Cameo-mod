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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal sealed partial class BotFogMemory
	{
		readonly Dictionary<uint, (int Value, int Tick)> aaNeedAircraft = [];
		readonly Dictionary<uint, (uint Carrier, int Value, int Tick)> aaNeedBoarded = [];
		readonly List<uint> aaNeedExpiredCargo = [];
		bool aaNeedWatching;
		int aaNeedOwnVersion = -1;
		int aaNeedTeamVersion = -1;
		bool aaNeedTeamServing;
		bool aaNeedProducer;

		internal long AaNeedSeenValue(out bool producerSeen)
		{
			if (!aaNeedWatching)
			{
				aaNeedWatching = true;
				viewer.World.ActorRemoved += AaNeedBoarding;
				viewer.World.ActorAdded += AaNeedDisembark;
			}

			var serving = TeamServing;
			var teamVersion = serving ? team.Generation : -1;
			if (ownTableVersion != aaNeedOwnVersion || teamVersion != aaNeedTeamVersion || serving != aaNeedTeamServing)
			{
				aaNeedOwnVersion = ownTableVersion;
				aaNeedTeamVersion = teamVersion;
				aaNeedTeamServing = serving;
				aaNeedAircraft.Clear();
				foreach (var enemy in viewer.World.Players)
				{
					if (enemy.NonCombatant || viewer.RelationshipWith(enemy) != PlayerRelationship.Enemy)
						continue;

					foreach (var record in Remembered(enemy))
					{
						aaNeedProducer |= record.ProducesAircraft;
						if (record.Aircraft)
							aaNeedAircraft[record.ActorID] = (record.Value, record.LastSeenTick);
					}
				}
			}

			producerSeen = aaNeedProducer;
			var tick = viewer.World.WorldTick;
			long total = 0;
			foreach (var (id, aircraft) in aaNeedAircraft)
				if (!aaNeedBoarded.TryGetValue(id, out var boarded) || boarded.Tick < aircraft.Tick)
					total += AaNeedSeenCA.Fade(aircraft.Value, tick - aircraft.Tick, ObservationTimeoutTicks);

			aaNeedExpiredCargo.Clear();
			foreach (var (passenger, boarded) in aaNeedBoarded)
			{
				if (tick - boarded.Tick >= ObservationTimeoutTicks)
					aaNeedExpiredCargo.Add(passenger);
				else if (aaNeedAircraft.TryGetValue(boarded.Carrier, out var carrier))
					total += AaNeedSeenCA.CargoValue(boarded.Value, boarded.Tick, carrier.Tick, tick, ObservationTimeoutTicks);
			}

			foreach (var id in aaNeedExpiredCargo)
				aaNeedBoarded.Remove(id);

			return total;
		}

		internal static bool AaNeedSees(OpenRA.Player observer, Actor actor) =>
			observer.Shroud.IsVisible(actor.Location) && actor.CanBeViewedByPlayer(observer);

		bool AaNeedSeesBoth(Actor passenger, Actor carrier) =>
			AaNeedSees(viewer, passenger) && AaNeedSees(viewer, carrier)
			|| (TeamReads(carrier.Owner) && team.SeesBoth(passenger, carrier));

		// RideTransport sets Passenger.Transport before removing the passenger from the world.
		// Both actors must be in the same observer's view at that moment. Never read a manifest.
		void AaNeedBoarding(Actor passenger)
		{
			if (passenger.IsDead || passenger.WillDispose || viewer.RelationshipWith(passenger.Owner) != PlayerRelationship.Enemy
				|| passenger.TraitOrDefault<Passenger>()?.Transport is not { IsInWorld: true } carrier
				|| !carrier.Info.HasTraitInfo<AircraftInfo>() || !AaNeedSeesBoth(passenger, carrier))
				return;

			if (SquadManagerBotModuleCA.DisguiseFools(passenger, viewer.PlayerActor))
				return;

			var value = passenger.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			if (value > 0)
				aaNeedBoarded[passenger.ActorID] = (carrier.ActorID, value, viewer.World.WorldTick);
		}

		void AaNeedDisembark(Actor passenger)
		{
			if (!aaNeedBoarded.ContainsKey(passenger.ActorID))
				return;

			if (AaNeedSees(viewer, passenger)
				|| (TeamReads(passenger.Owner) && team.SeesBoth(passenger, passenger)))
				aaNeedBoarded.Remove(passenger.ActorID);
		}
	}
}
