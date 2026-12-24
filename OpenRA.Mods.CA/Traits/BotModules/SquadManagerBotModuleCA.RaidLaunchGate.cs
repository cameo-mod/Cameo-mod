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
	/// <item>LOCAL test only (Orchestrator ruling 12-13 on Fable N1): each walkable lane is safe when the squad value covers the learned margin x the strongest
	/// remembered threat on that lane window and at the target cell. The whole enemy army is never read. At least one safe lane = launch, and the next RaidLanes
	/// pick keeps to the safe lanes (SquadCA.RaidGateSafe); a kept lane that turned unsafe is dropped so the pick chooses again.</item>
	/// <item>Fog honest: the threat is the seat's merged remembered threat grid (the same TankSneakExposure read the RaidLanes exposure uses). Nothing about an
	/// enemy's internal state or Player fields is read.</item>
	/// <item>Held (every lane unsafe, or the straight corridor unsafe when no lane set exists): no launch; the squad is dissolved through DismissSquad (its units
	/// go to the pool the team wave draws from) and no Guerrilla squad forms or grows for the learned cooldown (OpenGuerrillaSquad answers null).</item>
	/// <item>No draw ever (deterministic); runs only at a launch decision, O(lanes x lane length). Row off: every entry returns before reading anything.</item>
	/// </list>
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		const string RaidGateLaneMarginKnob = "rl.gate_lane_margin_permille";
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
		/// False = launch as before (row off, not a gated squad, or at least one safe route; unknown threat passes).
		/// </summary>
		internal bool RaidLaunchGateHolds(SquadCA owner, Actor leader)
		{
			if (!RaidLaunchGateOn || owner == null || owner.Type != SquadCAType.Guerrilla || owner.PressureHeld || owner.IsHunting || !owner.IsTargetValid)
				return false;

			var source = leader != null && !leader.IsDead && leader.IsInWorld ? leader : owner.Units.First().Actor;
			var from = source.Location;
			var to = World.Map.CellContaining(owner.Target.CenterPosition);

			var squadValue = SquadValueOf(owner);
			var margin = RaidGateKnob(RaidGateLaneMarginKnob, Info.RaidGateLaneMarginPermille, RaidLaunchGate.MinLaneMarginPermille, RaidLaunchGate.MaxLaneMarginPermille);
			if (RaidGateAnySafe(owner, source, from, to, squadValue, margin, out var lanes, out var safeLanes, out var lowestThreat))
			{
#if CAMEO_DEV_LOGGING
				BluffGate(owner, source, to, squadValue, true);
#endif
				RaidGateRow("launch", owner, source.ActorID, squadValue, lowestThreat, lanes, safeLanes, margin, 0);
				return false;
			}

			var cooldown = RaidGateKnob(RaidGateCooldownKnob, Info.RaidGateReformCooldownTicks, RaidLaunchGate.MinCooldownTicks, RaidLaunchGate.MaxCooldownTicks);
			raidGateReformUntilTick = World.WorldTick + cooldown;
#if CAMEO_DEV_LOGGING
			BluffGate(owner, source, to, squadValue, false);
#endif
			RaidGateRow("hold", owner, source.ActorID, squadValue, lowestThreat, lanes, safeLanes, margin, cooldown);
			DismissSquad(owner);
			return true;
		}

		/// <summary>
		/// True = at least one safe route. RaidLanes on with a lane set for the target's enemy start: every lane the squad's locomotor can walk is tested (the
		/// strongest remembered threat on its window and at the target cell); the safe ones go to owner.RaidGateSafe for the next pick, and a kept lane that is
		/// unsafe is dropped. Otherwise the straight corridor from the squad to the target is the one route. lowestThreat = the threat of the safest route.
		/// </summary>
		bool RaidGateAnySafe(SquadCA owner, Actor source, CPos from, CPos to, long squadValue, int margin, out int lanes, out int safeLanes, out long lowestThreat)
		{
			owner.RaidGateSafe = null;
			lanes = 0;
			safeLanes = 0;
			var target = (long)TankSneakExposure(to);
			if (RaidLanesOn && RaidLaneEnemyStartNear(to, out var enemyStart))
			{
				var set = RaidLaneSetFor(enemyStart);
				if (set != null && set.Lanes.Count > 0)
				{
					var locomotor = source.TraitOrDefault<Mobile>()?.Locomotor;
					var mask = new bool[set.Lanes.Count];
					lowestThreat = long.MaxValue;
					for (var i = 0; i < set.Lanes.Count; i++)
					{
						var lane = set.Lanes[i];
						if (locomotor != null)
						{
							_ = RaidLaneWalk(lane, locomotor, from, to, out var blocked);
							if (blocked)
								continue;
						}

						lanes++;
						var threat = Math.Max(target, RaidGateLaneMax(lane, from, to));
						lowestThreat = Math.Min(lowestThreat, threat);
						if (RaidLaunchGate.Safe(squadValue, threat, margin))
						{
							mask[i] = true;
							safeLanes++;
						}
					}

					if (lanes > 0)
					{
						owner.RaidGateSafe = mask;
						owner.RaidGateEnemyStart = enemyStart;
						if (owner.RaidLaneIndex >= 0 && owner.RaidLaneEnemyStart == enemyStart && owner.RaidLaneIndex < mask.Length && !mask[owner.RaidLaneIndex])
							owner.RaidLaneIndex = -1;

						return safeLanes > 0;
					}
				}
			}

			var corridor = RaidLanes.Densify(new[] { (from.X, from.Y), (to.X, to.Y) });
			lowestThreat = Math.Max(target, RaidLaunchGate.MaxAlong(corridor, RaidLaneSampleStep, RaidGateThreatAt));
			return RaidLaunchGate.Safe(squadValue, lowestThreat, margin);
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

		/// <summary>DEV only: one row per gate decision (reason launch or hold) with the squad value, the threat of the safest route, the walkable and safe lane
		/// counts (0 lanes = the straight corridor was tested), the margin and the cooldown of a hold.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		void RaidGateRow(string decision, SquadCA owner, uint leaderId, long squadValue, long lowestThreat, int lanes, int safeLanes, int marginPermille, int cooldown)
		{
			var line = PressureLine("raid_gate", decision, null, true);
			if (line == null)
				return;

			CommitPressure(line.Str("source", RaidLaneSource(owner)).Long("leader", leaderId).Int("units", owner.Units.Count)
				.Long("squad_value", squadValue).Long("lane_threat", lowestThreat).Int("lanes", lanes).Int("safe_lanes", safeLanes)
				.Int("lane_margin_permille", marginPermille).Int("cooldown", cooldown));
		}
	}
}
