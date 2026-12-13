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
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// RL_launch_gate (RCA_NO_WAVE_FRONTRUNNER_01 1674ae9a, section 1.3 item 2 and 1.5 item 3; row raid_launch_gate): the world half of the guerrilla launch
	/// safety gate. The pure rule is Squads/RaidLaunchGate.cs.
	/// <list type="bullet">
	/// <item>Asked by GroundUnitsIdleStateCA right before a Guerrilla squad leaves Idle (the L09 launches and the L10 aggression launch), so before
	/// RaidLanes commits it to a lane. Harass, Rush and every other squad type are never asked.</item>
	/// <item>Fog honest: laneThreat is the seat's merged remembered threat grid (the same TankSneakExposure read the RaidLanes exposure uses) along the lane
	/// window and at the target cell; armyThreat is the fog-honest enemy army estimate (IBotEnemyStrengthEstimate, BOT_ARMY_ESTIMATE E1-b) of the enemy that
	/// owns the target, counted only once that enemy's army was ever seen. Nothing about an enemy's internal state or Player fields is read.</item>
	/// <item>Held: no launch; the squad is dissolved through DismissSquad (its units go to the pool the team wave draws from) and no Guerrilla squad forms or
	/// grows for the learned cooldown (OpenGuerrillaSquad answers null).</item>
	/// <item>No draw ever (deterministic); runs only at a launch decision, O(lanes x lane length). Row off: every entry returns before reading anything.</item>
	/// </list>
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		const string RaidGateLaneMarginKnob = "rl.gate_lane_margin_permille";
		const string RaidGateArmyShareKnob = "rl.gate_army_share_permille";
		const string RaidGateCooldownKnob = "rl.gate_reform_cooldown_ticks";

		AblationLatch ablateRaidLaunchGate;
		IBotLearnedKnobs raidGateKnobs;
		bool raidGateKnobsSearched;

		// The world tick before which no Guerrilla squad forms or grows after a held launch. Written only while the row is on (0 = none). Transient.
		int raidGateReformUntilTick;

		/// <summary>The gate is used (Info switch and the DEV row raid_launch_gate). Off = a Guerrilla squad leaves Idle as before.</summary>
		internal bool RaidLaunchGateOn => Info.RaidLaunchGate && !ablateRaidLaunchGate.Off(Player, AblationIds.RaidLaunchGate);

		/// <summary>The re-form cooldown of a held launch is running. The tick test comes first: with the row off the tick is never written, so this is false
		/// before the switch is read.</summary>
		internal bool RaidLaunchGateCoolingDown => raidGateReformUntilTick > World.WorldTick && RaidLaunchGateOn;

		int RaidGateKnob(string key, int prior, int min, int max)
		{
			if (!raidGateKnobsSearched)
			{
				raidGateKnobsSearched = true;
				raidGateKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			return RefineryLearn.Resolve(raidGateKnobs, key, prior, min, max);
		}

		/// <summary>
		/// RL_launch_gate: true = the Guerrilla squad must not launch; it has been dissolved into the pool and the re-form cooldown is set (the caller returns).
		/// False = launch as before (row off, not a gated squad, or the squad covers both thresholds; unknown threat passes).
		/// </summary>
		internal bool RaidLaunchGateHolds(SquadCA owner, Actor leader)
		{
			if (!RaidLaunchGateOn || owner == null || owner.Type != SquadCAType.Guerrilla || owner.PressureHeld || owner.IsHunting || !owner.IsTargetValid)
				return false;

			var source = leader != null && !leader.IsDead && leader.IsInWorld ? leader : owner.Units.First().Actor;
			var from = source.Location;
			var to = World.Map.CellContaining(owner.Target.CenterPosition);

			var squadValue = SquadValueOf(owner);
			var laneThreat = RaidGateLaneThreat(owner, source, from, to);
			var armyThreat = RaidGateArmyThreat(owner);
			var margin = RaidGateKnob(RaidGateLaneMarginKnob, Info.RaidGateLaneMarginPermille, RaidLaunchGate.MinLaneMarginPermille, RaidLaunchGate.MaxLaneMarginPermille);
			var share = RaidGateKnob(RaidGateArmyShareKnob, Info.RaidGateArmySharePermille, RaidLaunchGate.MinArmySharePermille, RaidLaunchGate.MaxArmySharePermille);

			if (RaidLaunchGate.Launch(squadValue, laneThreat, armyThreat, margin, share))
			{
				RaidGateRow("launch", owner, source.ActorID, squadValue, laneThreat, armyThreat, margin, share, 0);
				return false;
			}

			var cooldown = RaidGateKnob(RaidGateCooldownKnob, Info.RaidGateReformCooldownTicks, RaidLaunchGate.MinCooldownTicks, RaidLaunchGate.MaxCooldownTicks);
			raidGateReformUntilTick = World.WorldTick + cooldown;
			RaidGateRow("hold", owner, source.ActorID, squadValue, laneThreat, armyThreat, margin, share, cooldown);
			DismissSquad(owner);
			return true;
		}

		/// <summary>
		/// laneThreat: the strongest remembered threat at the target cell and along the lane the squad will walk. RaidLanes on with a lane set: the lane the
		/// squad already keeps, else the safest lane its locomotor can walk (the pick has not happened yet and draws nothing here). Otherwise the straight
		/// corridor from the squad to the target.
		/// </summary>
		long RaidGateLaneThreat(SquadCA owner, Actor source, CPos from, CPos to)
		{
			var target = (long)TankSneakExposure(to);
			if (RaidLanesOn && RaidLaneEnemyStartNear(to, out var enemyStart))
			{
				var set = RaidLaneSetFor(enemyStart);
				if (set != null && set.Lanes.Count > 0)
				{
					if (owner.RaidLaneIndex >= 0 && owner.RaidLaneEnemyStart == enemyStart && owner.RaidLaneIndex < set.Lanes.Count)
						return Math.Max(target, RaidGateLaneMax(set.Lanes[owner.RaidLaneIndex], from, to));

					var locomotor = source.TraitOrDefault<Mobile>()?.Locomotor;
					var best = long.MaxValue;
					foreach (var lane in set.Lanes)
					{
						if (locomotor != null)
						{
							_ = RaidLaneWalk(lane, locomotor, from, to, out var blocked);
							if (blocked)
								continue;
						}

						best = Math.Min(best, RaidGateLaneMax(lane, from, to));
					}

					if (best != long.MaxValue)
						return Math.Max(target, best);
				}
			}

			var corridor = RaidLanes.Densify(new[] { (from.X, from.Y), (to.X, to.Y) });
			return Math.Max(target, RaidLaunchGate.MaxAlong(corridor, RaidLaneSampleStep, RaidGateThreatAt));
		}

		/// <summary>The strongest remembered threat on one lane between the waypoint nearest the squad and the one nearest the target (the RaidLanes walk window).</summary>
		long RaidGateLaneMax(RaidLane lane, CPos from, CPos to)
		{
			var (start, end) = RaidLanes.Window(lane.Points, from.X, from.Y, to.X, to.Y);
			var points = new List<(int X, int Y)> { (from.X, from.Y) };
			if (start >= 0)
				for (var i = start + 1; i <= end; i++)
					points.Add(lane.Points[i]);

			points.Add((to.X, to.Y));
			return RaidLaunchGate.MaxAlong(RaidLanes.Densify(points), RaidLaneSampleStep, RaidGateThreatAt);
		}

		long RaidGateThreatAt(int x, int y) => TankSneakExposure(new CPos(x, y));

		/// <summary>
		/// armyThreat: the fog-honest estimate of the army of the enemy that owns the target (an enemy whose army was never seen is unknown = 0). A target with
		/// no owner (a cell) takes the largest estimate among the enemies whose army was seen. No estimate provider armed = 0 (unknown passes).
		/// </summary>
		long RaidGateArmyThreat(SquadCA owner)
		{
			if (enemyEstimates == null)
				return 0;

			var target = owner.Target;
			var targetOwner = target.Type == TargetType.Actor ? target.Actor?.Owner
				: target.Type == TargetType.FrozenActor ? target.FrozenActor?.Owner
				: null;

			long army = 0;
			foreach (var estimate in enemyEstimates)
			{
				if (estimate == null || !estimate.Armed)
					continue;

				// One frame reference per decision (the seam's rule: never mix two passes).
				var frame = estimate.Current;
				if (frame == null)
					continue;

				if (targetOwner != null)
				{
					var slot = estimate.Slot(targetOwner);
					if (slot >= 0 && frame.AgeTicks(slot) != int.MaxValue)
						army = Math.Max(army, frame.Army(slot));

					continue;
				}

				for (var slot = 0; slot < frame.Slots; slot++)
					if (frame.AgeTicks(slot) != int.MaxValue)
						army = Math.Max(army, frame.Army(slot));
			}

			return army;
		}

		/// <summary>DEV only: one row per gate decision (launch or hold) with the squad value, both threats, both thresholds and the cooldown of a hold.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void RaidGateRow(string decision, SquadCA owner, uint leaderId, long squadValue, long laneThreat, long armyThreat, int marginPermille, int sharePermille, int cooldown)
		{
			var line = PressureLine("raid_gate", decision, null, true);
			if (line == null)
				return;

			CommitPressure(line.Str("decision", decision).Str("source", RaidLaneSource(owner)).Long("leader", leaderId).Int("units", owner.Units.Count)
				.Long("squad_value", squadValue).Long("lane_threat", laneThreat).Long("army_threat", armyThreat)
				.Int("lane_margin_permille", marginPermille).Int("army_share_permille", sharePermille).Int("cooldown", cooldown));
		}
	}
}
