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

// A copy of an upstream Cameo warhead with a guard against an invalid target.
// The Generals weapons use this copy.
// Two options, both off by default so every other weapon behaves as before:
// UnloadPassengers: eject transport passengers before neutralizing the vehicle, so cargo ownership and disabled movement do not keep them inside.
// Retail evacuates them (TransportContain.cpp 645-657).
// KillPassengersOf: when the target has one of these target types, its passengers are taken out of the cargo and killed before the owner
// change (retail ActiveBody.cpp 389-440: a sniped combat bike's rider dies and the bike is left empty).

using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Warheads
{
	[Desc("Changes targets to neutral.")]
	public class GeneralsChangeOwnerToNeutralWarhead : Warhead
	{
		[Desc("Faction to change to.")]
		public readonly string Owner = "Neutral";

		[Desc("Radius around the impact that is searched when the impact has no actor target.")]
		public readonly WDist Range = WDist.FromCells(1);

		[Desc("Evacuate transport passengers under their original owner before neutralizing the vehicle.")]
		public readonly bool UnloadPassengers = false;

		[Desc("Targets with one of these target types lose their passengers: each is taken out of the cargo and killed before the owner change.")]
		public readonly BitSet<TargetableType> KillPassengersOf;

		[Desc("Also change actors of the firer's own player, as retail's neutron shell does.")]
		public readonly bool AffectOwn = false;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			// A projectile can outlive its target: the actor dies, or is otherwise
			// gone, between firing and impact, and the Target degrades to Invalid.
			// `Target.CenterPosition` THROWS for an Invalid target (Target.cs:169),
			// so the non-Actor branch below took the whole match down with
			// "Attempting to query the position of an invalid Target".
			// Every equivalent warhead in OpenRA.Mods.Common opens with this guard;
			// see CreateEffectWarhead.cs:115, FireClusterWarhead.cs:49,
			// LeaveSmudgeWarhead.cs:36, DestroyResourceWarhead.cs:34.
			if (target.Type == TargetType.Invalid)
				return;

			var firedBy = args.SourceActor;
			var actors = target.Type == TargetType.Actor ? new[] { target.Actor } :
				firedBy.World.FindActorsInCircle(target.CenterPosition, Range);

			foreach (var a in actors)
			{
				// Nothing on the firer's own actors, unless the weapon spares nobody
				if (Spares(a.Owner == firedBy.Owner, AffectOwn))
					continue;

				if (!target.IsValidFor(firedBy))
					return;

				if (!IsValidAgainst(a, firedBy))
					continue;

				if (!KillPassengersOf.IsEmpty && KillPassengersOf.Overlaps(a.GetEnabledTargetTypes()))
				{
					var cargo = a.TraitOrDefault<Cargo>();
					if (cargo != null)
						foreach (var p in cargo.Passengers.ToArray())
						{
							cargo.Unload(a, p);
							p.Kill(firedBy);
						}
				}

				var neutral = a.World.Players.First(p => p.InternalName == Owner);

				if (UnloadPassengers)
				{
					a.CancelActivity();
					EvacuatePassengers(a);
					a.ChangeOwner(neutral);
				}
				else
				{
					a.ChangeOwner(neutral); // Permanent

					// Stop shooting, you have new enemies
					a.CancelActivity();
				}
			}
		}
		/// <summary>Whether an actor is left alone because it is the firer's own.</summary>
		public static bool Spares(bool ownActor, bool affectOwn)
		{
			return ownActor && !affectOwn;
		}

		static void EvacuatePassengers(Actor carrier)
		{
			var cargo = carrier.TraitOrDefault<Cargo>();
			if (cargo == null)
				return;

			var location = carrier.Location;
			var spawn = carrier.CenterPosition;
			foreach (var passenger in cargo.Passengers.ToArray())
			{
				// Remove the passenger before ChangeOwner can transfer off-world cargo.
				cargo.Unload(carrier, passenger);
				carrier.World.AddFrameEndTask(world =>
				{
					if (passenger.Disposed || passenger.IsDead)
						return;

					var positionable = passenger.Trait<IPositionable>();
					var exit = carrier.IsInWorld && !carrier.IsDead ? cargo.ChooseExitSubCell(passenger) : null;
					if (exit.HasValue)
						positionable.SetPosition(passenger, exit.Value.Cell, exit.Value.SubCell);
					else
					{
						var nearby = world.Map.FindTilesInCircle(location, 5)
							.Select(cell => (Cell: cell, SubCell: positionable.GetAvailableSubCell(cell)))
							.Where(candidate => candidate.SubCell != SubCell.Invalid)
							.Select(candidate => ((CPos Cell, SubCell SubCell)?)candidate)
							.FirstOrDefault();

						if (nearby.HasValue)
							positionable.SetPosition(passenger, nearby.Value.Cell, nearby.Value.SubCell);
						else
							positionable.SetPosition(passenger, location);
					}

					positionable.SetCenterPosition(passenger, spawn);
					passenger.Trait<Passenger>().OnBeforeAddedToWorld(passenger);
					world.Add(passenger);
				});
			}
		}

	}
}
