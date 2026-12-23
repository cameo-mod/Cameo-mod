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

// Retail BunkerBusterBehavior::bustTheBunker (BunkerBusterBehavior.cpp): when the bomb dies, the object it was aimed at is busted only if
// contain->isBustable(). GarrisonContain, TunnelContain and CaveContain answer TRUE; OpenContain answers FALSE, and so do the containers
// built on it (TransportContain: Battle Bus, Listening Outpost, Overlord Battle Bunker; HelixContain; InternetHackContain; OverlordContain).
// With an OccupantDamageWeaponTemplate set (BunkerBusterAntiTunnelGarrisonWeaponWithABigName) every occupant is thrown out
// (harmAndForceExitAllContained) and takes a flat 100.0 damage of type PARTICLE_BEAM, DeathType EXPLODED. HumanArmor takes PARTICLE_BEAM at
// 150%, TankArmor at 100%. TunnelContain throws out the player's whole tunnel network at the tunnel that was hit.
// Here: a bustable container is a building with Cargo or SharedCargo that ExemptActors does not name. Pack health is 120 x retail.

using System.Collections.Generic;
using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Warheads
{
	public static class GeneralsBunkerBustRules
	{
		public static bool Bustable(bool isBuilding, bool holdsUnits, bool exempt)
		{
			return isBuilding && holdsUnits && !exempt;
		}

		public static int Damage(int damage, bool infantry, int infantryPercent)
		{
			return infantry ? damage * infantryPercent / 100 : damage;
		}
	}

	[Desc("Throws every unit out of the garrisoned building or tunnel that was hit and damages each of them.")]
	public class GeneralsBunkerBustWarhead : Warhead
	{
		[Desc("Damage each occupant takes (retail 100, times 120 for this pack's health).")]
		public readonly int Damage = 12000;

		[Desc("Percentage of Damage an occupant with one of InfantryTargetTypes takes (retail HumanArmor PARTICLE_BEAM 150%).")]
		public readonly int InfantryDamagePercent = 150;

		[Desc("Target types of the occupants that take the infantry damage percent.")]
		public readonly BitSet<TargetableType> InfantryTargetTypes;

		[Desc("Damage types of the damage the occupants take.")]
		public readonly BitSet<DamageType> DamageTypes;

		[Desc("How far from the impact a building's edge may be and still count as the one hit.")]
		public readonly WDist Spread = new(512);

		[Desc("Buildings whose occupants are safe (retail contain modules that are not bustable).")]
		public readonly HashSet<string> ExemptActors = [];

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type == TargetType.Invalid)
				return;

			var firedBy = args.SourceActor;
			var world = firedBy.World;
			var pos = target.CenterPosition;
			var hit = world.FindActorsOnCircle(pos, Spread)
				.Where(a => !a.IsDead && a.IsInWorld
					&& GeneralsBunkerBustRules.Bustable(a.Info.HasTraitInfo<BuildingInfo>(), HoldsUnits(a), ExemptActors.Contains(a.Info.Name)))
				.Select(a => (Actor: a, Distance: Edge(a, pos)))
				.Where(c => c.Distance <= Spread.Length)
				.OrderBy(c => c.Distance)
				.ThenBy(c => c.Actor.ActorID)
				.Select(c => c.Actor)
				.FirstOrDefault();

			if (hit == null || !IsValidAgainst(hit, firedBy))
				return;

			var cargo = hit.TraitOrDefault<Cargo>();
			if (cargo != null)
				foreach (var p in cargo.Passengers.ToArray())
				{
					cargo.Unload(hit, p);
					ThrowOut(hit, p, firedBy, () => cargo.ChooseExitSubCell(p), () => p.Trait<Passenger>().OnBeforeAddedToWorld(p));
				}

			var shared = hit.TraitOrDefault<SharedCargo>();
			if (shared != null)
				foreach (var p in shared.Manager.Passengers.ToArray())
				{
					shared.Unload(hit, p);
					ThrowOut(hit, p, firedBy, () => null, () => { });
				}
		}

		static bool HoldsUnits(Actor a)
		{
			var cargo = a.TraitOrDefault<Cargo>();
			if (cargo != null && !cargo.IsEmpty())
				return true;

			var shared = a.TraitOrDefault<SharedCargo>();
			return shared != null && !shared.Manager.IsEmpty();
		}

		static int Edge(Actor a, WPos pos)
		{
			var shapes = a.TraitsImplementing<HitShape>().Where(s => !s.IsTraitDisabled).ToArray();
			return shapes.Length == 0 ? (a.CenterPosition - pos).HorizontalLength
				: shapes.Min(s => s.DistanceFromEdge(a, pos).Length);
		}

		void ThrowOut(Actor building, Actor passenger, Actor firedBy, System.Func<(CPos Cell, SubCell SubCell)?> exit, System.Action beforeAdd)
		{
			var location = building.Location;
			var spawn = building.CenterPosition;
			building.World.AddFrameEndTask(world =>
			{
				if (passenger.Disposed || passenger.IsDead)
					return;

				var positionable = passenger.Trait<IPositionable>();
				var cell = exit() ?? world.Map.FindTilesInCircle(location, 5)
					.Select(c => (Cell: c, SubCell: positionable.GetAvailableSubCell(c)))
					.Where(c => c.SubCell != SubCell.Invalid)
					.Select(c => ((CPos Cell, SubCell SubCell)?)c)
					.FirstOrDefault();

				if (cell.HasValue)
					positionable.SetPosition(passenger, cell.Value.Cell, cell.Value.SubCell);
				else
					positionable.SetPosition(passenger, location);

				positionable.SetCenterPosition(passenger, spawn);
				passenger.CancelActivity();
				beforeAdd();
				world.Add(passenger);

				var health = passenger.TraitOrDefault<Health>();
				if (health == null)
					return;

				var infantry = InfantryTargetTypes.Overlaps(passenger.GetEnabledTargetTypes());
				var damage = GeneralsBunkerBustRules.Damage(Damage, infantry, InfantryDamagePercent);
				health.InflictDamage(passenger, firedBy, new Damage(damage, DamageTypes), false);
			});
		}
	}
}
