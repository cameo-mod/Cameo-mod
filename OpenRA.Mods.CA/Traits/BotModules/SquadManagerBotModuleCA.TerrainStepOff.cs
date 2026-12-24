#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("An idle or gathering unit that loses health to the terrain it stands on (Tiberium) moves once to the nearest cell that does not hurt it.")]
		public readonly bool TerrainStepOff = false;
	}

	// TIB-STEP-OFF-01 (Orchestrator 12-22). What hurts is read from the damage the unit takes and its own DamagedByTerrain traits, never from a type list: a unit that is
	// immune takes no damage, one that heals there does not lose health, and both stay. The unit gets one plain Move; its squad, duty and lease do not change.
	public partial class SquadManagerBotModuleCA
	{
		readonly record struct StepWatch(int Due, int Health, bool Rest, CPos? To);

		readonly Dictionary<Actor, StepWatch> stepWatch = new();
		readonly Queue<Actor> stepQueue = new();
		AblationLatch ablateTerrainStepOff;

		bool TerrainStepOffOn => Info.TerrainStepOff && !ablateTerrainStepOff.Off(Player, AblationIds.TerrainStepOff01);

		// Terrain damages through the world actor. Called for every damage event of this bot's actors, so the cheap tests come first.
		void NoteTerrainHurt(Actor unit, AttackInfo hit)
		{
			if (hit.Attacker != World.WorldActor || hit.Damage is not { Value: > 0 } || unit.Owner != Player)
				return;

			if (hit.DamageState == DamageState.Dead)
			{
				TerrainStepRow(unit, "died", null, null, 0, 0);
				return;
			}

			if (stepWatch.Count >= TerrainStepOffCA.MaxWatched || stepWatch.ContainsKey(unit) || unit.IsDead || !unit.IsInWorld || !unit.IsIdle
				|| FirePriorityAsset(unit) || !TerrainStepOffOn)
				return;

			var health = unit.TraitOrDefault<IHealth>()?.HP ?? 0;
			stepWatch.Add(unit, new StepWatch(World.WorldTick + TerrainStepOffCA.WatchTicks, health, false, null));
			stepQueue.Enqueue(unit);
		}

		// Every bot tick: a few lookups, and at most one cell search.
		void TerrainStepOffTick(IBot bot)
		{
			for (var i = Math.Min(TerrainStepOffCA.LookupsPerTick, stepQueue.Count); i > 0; i--)
			{
				var unit = stepQueue.Dequeue();
				var watch = stepWatch[unit];
				if (World.WorldTick < watch.Due)
				{
					stepQueue.Enqueue(unit);
					continue;
				}

				// The next terrain damage after this starts a new watch.
				stepWatch.Remove(unit);
				if (watch.Rest || !TerrainStepOffOn || !StepOffDue(unit, watch.Health, out var squad, out var mobile, out var hurting))
					continue;

				StepOff(bot, unit, squad, mobile, hurting);
				return;
			}
		}

		// Idle, gathering or on a quiet guard only. A unit in a fight or a fire response, waiting for repair, or held by another module stays with that order.
		bool StepOffDue(Actor unit, int health, out SquadCA squad, out Mobile mobile, out DamagedByTerrain[] hurting)
		{
			squad = null;
			mobile = null;
			hurting = null;
			if (unitCannotBeOrdered(unit) || !unit.IsIdle || unit.Location.Layer != 0
				|| !TerrainStepOffCA.StillHurt(health, unit.TraitOrDefault<IHealth>()?.HP ?? 0))
				return false;

			hurting = unit.TraitsImplementing<DamagedByTerrain>().Where(t => !t.IsTraitDisabled && t.Info.Damage > 0).ToArray();
			if (!TerrainHurts(hurting, unit.Location))
				return false;

			mobile = unit.TraitOrDefault<Mobile>();
			if (mobile == null || mobile.IsTraitDisabled || mobile.IsTraitPaused || mobile.IsImmovable)
				return false;

			var leases = BotUnitLeases.Of(Player);
			if (leases?.LeaseOf(unit) is { Purpose: BotLeasePurpose.Repair })
				return false;

			// A guard with nothing to fight steps inside its own area (StepArea) and keeps its duty; one with a target it can see, or a cell to go to, is busy.
			squad = SquadFireRulesCA.FirstValidOwner(Squads, s => s.IsValid, s => s.Units.Any(u => u.Actor == unit));
			if (OnGuard(squad))
				return !(squad.IsTargetValid && squad.IsTargetVisible) && !fireUnits.ContainsKey(unit) && !BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner);

			if (!FireEligible(unit, leases))
				return false;

			if (squad != null)
				return FireMayInterrupt(squad);

			// With the idle-pool lease on, only a unit this module holds; nothing is claimed here.
			return !IdlePoolOn(leases) || leases.LeaseOf(unit)?.Owner == LeaseOwner;
		}

		static bool OnGuard(SquadCA squad) => squad is { Type: SquadCAType.Protection }
			&& squad.FuzzyStateMachine?.CurrentState is UnitsForProtectionIdleState or UnitsForProtectionAttackState;

		// Where the step may end. No squad: anywhere the search reaches.
		Func<CPos, bool> StepArea(SquadCA squad, CPos from)
		{
			// A gathering unit stays inside the circle that counts as arrived (or no farther out than it stands), so the team's push does not wait for it.
			if (squad?.FuzzyStateMachine?.CurrentState is TeamLeadGatherStateCA gather)
			{
				var rally = World.Map.CellContaining(TeamLeadRallyOf(squad, gather.TeamOrder));
				var reach = Math.Max((from - rally).LengthSquared, (Info.TeamLeadArriveCells - 1) * (Info.TeamLeadArriveCells - 1));
				return c => (c - rally).LengthSquared <= reach;
			}

			if (!OnGuard(squad))
				return _ => true;

			// A guard: inside its leash (without one, inside its scan radius around the leader) and, while it holds a rally point, inside that circle too.
			// The guard's own state calls it back from outside these, so a step that ends inside is not undone.
			var leash = ProtectLeashApplies(squad) ? ProtectLeashCellsNow() : -1;
			var leader = squad.Units[0].Actor.Location;
			var holds = TryGetProtectionRally(out var post);
			return c => (leash >= 0 ? !ProtectBeyond(squad, c, leash) : (c - leader).LengthSquared <= Info.ProtectionScanRadius * Info.ProtectionScanRadius)
				&& (!holds || (c - post).LengthSquared <= Info.LureRallyRadiusCells * Info.LureRallyRadiusCells);
		}

		void StepOff(IBot bot, Actor unit, SquadCA squad, Mobile mobile, DamagedByTerrain[] hurting)
		{
			var from = unit.Location;
			var enemies = new List<CPos>();
			foreach (var a in World.FindActorsInCircle(unit.CenterPosition, WDist.FromCells(TerrainStepOffCA.EnemyCells + TerrainStepOffCA.Steps)))
				if (FireVisible(a))
					enemies.Add(a.Location);

			// Never toward the enemy: no cell on the way or at the end is nearer to the nearest visible enemy, and the end has no more remembered threat.
			var nearest = TerrainStepOffCA.NearestSquared(from, enemies);
			var threat = threatProviders.MergedThreatAt(from);
			var taken = new HashSet<CPos>();
			foreach (var other in stepWatch.Values)
				if (other.To is CPos to)
					taken.Add(to);

			var inArea = StepArea(squad, from);
			var cell = TerrainStepOffCA.FirstCell(from, TerrainStepOffCA.Steps,
				(a, b) => StepPassable(mobile, a, b) && TerrainStepOffCA.NearestSquared(b, enemies) >= nearest,
				c => inArea(c) && !TerrainHurts(hurting, c) && !taken.Contains(c) && !StepCellSeen(c, false)
					&& threatProviders.MergedThreatAt(c) <= threat);

			stepWatch.Add(unit, new StepWatch(World.WorldTick + TerrainStepOffCA.RestTicks, 0, true, cell));
			stepQueue.Enqueue(unit);
			if (cell.HasValue)
				SquadOrderDoor.Issue(bot, new Order("Move", unit, Target.FromCell(World, cell.Value), false));

			TerrainStepRow(unit, cell.HasValue ? "step" : "no_cell", squad, cell, unit.TraitOrDefault<IHealth>()?.HP ?? 0, enemies.Count);
		}

		bool TerrainHurts(DamagedByTerrain[] hurting, CPos cell)
		{
			if (hurting.Length == 0)
				return false;

			var type = World.Map.GetTerrainInfo(cell).Type;
			foreach (var trait in hurting)
				if (trait.Info.Terrain.Contains(type))
					return true;

			return false;
		}

		// The locomotor's cost is also unreachable outside the map, so the height is read only inside it.
		bool StepPassable(Mobile mobile, CPos from, CPos to) =>
			mobile.Locomotor.MovementCostForCell(to) != PathGraph.MovementCostForUnreachableCell
				&& (World.Map.Grid.MaximumTerrainHeight == 0 || Math.Abs(World.Map.Height[to] - World.Map.Height[from]) <= 1)
				&& !StepCellSeen(to, true);

		// Fog-honest: only what this player can view fills a cell.
		bool StepCellSeen(CPos cell, bool buildingsOnly)
		{
			foreach (var a in World.ActorMap.GetActorsAt(cell))
				if ((!buildingsOnly || a.Info.HasTraitInfo<BuildingInfo>()) && a.CanBeViewedByPlayer(Player))
					return true;

			return false;
		}

		// DEV row (topic terrain_step): step, no_cell, or died (the ground gave the last hit, in any order or state, switch on or off).
		void TerrainStepRow(Actor unit, string reason, SquadCA squad, CPos? to, int health, int enemies)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			var at = unit.Location;
			var row = BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat).Str("topic", "terrain_step").Str("reason", reason)
				.Long("unit_id", unit.ActorID).Str("unit_type", unit.Info.Name).Str("squad_type", squad?.Type.ToString() ?? "none")
				.Str("terrain", World.Map.GetTerrainInfo(at).Type).Int("x", at.X).Int("y", at.Y).Int("health", health).Int("enemies", enemies);
			if (to is CPos cell)
				row.Int("to_x", cell.X).Int("to_y", cell.Y);

			decisionHub.Decisions.Commit(row);
#endif
		}
	}
}
