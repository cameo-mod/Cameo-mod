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
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("RAID-REMEMBERED-01 (row raid_remembered): with no enemy harvester or refinery in view, a raid may start toward a remembered enemy refinery. Off in code; needs RaidHarvEnabled.")]
		public readonly bool RaidRememberedEnabled = false;

		[Desc("RAID-REMEMBERED-01: a refinery last seen longer ago than this many ticks is too old to start a raid toward.")]
		public readonly int RaidRememberedMaxAgeTicks = 7500;
	}

	public enum RaidRememberedStep
	{
		Walk,
		Found,
		SeenEmpty,
		NotVerified
	}

	public static class RaidRememberedGoal
	{
		/// <summary>
		/// What one travel step means for a remembered goal. Found = the target passes the visibility resolver now. SeenEmpty = the seat sees the goal's cell and no
		/// target. NotVerified = the cell stayed out of sight until the travel time ran out, so nothing is known. Walk = go on.
		/// </summary>
		public static RaidRememberedStep Judge(bool targetSeen, bool cellSeen, int ticksTravelled, int travelLimit)
		{
			if (targetSeen)
				return RaidRememberedStep.Found;

			if (cellSeen)
				return RaidRememberedStep.SeenEmpty;

			return ticksTravelled > travelLimit ? RaidRememberedStep.NotVerified : RaidRememberedStep.Walk;
		}
	}

	// RAID-REMEMBERED-01: the raid's goal from memory. Fog honesty: the place comes from the observed-economy record, the type and owner from the frozen copy this player holds;
	// no live actor is read until it passes the raid's visibility resolver again. The size gate, the risk gate and the route search are the ones of a visible target.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateRaidRemembered;

		/// <summary>The observed economy the last visible pick fetched; the remembered pick of the same call reads it instead of asking the providers again.</summary>
		List<BotObservedEnemy> raidPickEconomy;

		/// <summary>Refineries a remembered raid of this seat left for: the sighting tick it used and the tick from which the same sighting may be used again.</summary>
		readonly Dictionary<uint, (int Seen, int RetryAt)> raidRememberedTried = new();

		/// <summary>The remembered search's own clock, so it never delays the pick of a visible target.</summary>
		int raidRememberedNextTick;

		internal bool RaidRememberedOn => Info.RaidRememberedEnabled && !ablateRaidRemembered.Off(Player, AblationIds.RaidRemembered);

		/// <summary>Called only when the visible pick found nothing, behind the same gate (row, throttle, quiet squad, recall, all-in).</summary>
		bool TryRaidRemembered(SquadCA squad, List<BotObservedEnemy> economy, int now)
		{
			if (!RaidRememberedOn || now < raidRememberedNextTick)
				return false;

			raidRememberedNextTick = now + RaidEvalTicks;
			var cand = RaidRememberedCandidate(squad.Units[0].Actor.CenterPosition, economy, now);
			if (cand == null)
				return false;

			var visibleClock = raidNextEvalTick;
			var launched = RaidEvaluateGoal(squad, cand.Value, null, now);

			// A later retry asked for by the evaluation (a hold, or a search that waits for the budget) belongs to this search, not to the visible pick.
			if (!launched && raidNextEvalTick > now)
			{
				raidRememberedNextTick = raidNextEvalTick;
				raidNextEvalTick = visibleClock;
			}

			return launched;
		}

		/// <summary>
		/// The team's assigned target when it is one of the remembered refineries, else the one nearest to the lane aim (the last harvester sighting gives the
		/// direction, the refinery is the goal), else the nearest to the squad. Ties by id. A sighting that is too old, or that a raid used and whose back-off still runs, is skipped.
		/// </summary>
		RaidCandidate? RaidRememberedCandidate(WPos from, List<BotObservedEnemy> economy, int now)
		{
			var layer = Player.FrozenActorLayer;
			if (layer == null)
				return null;

			var lane = RaidLaneAim(economy);
			var aim = lane.HasValue ? World.Map.CenterOfCell(lane.Value) : from;
			var assigned = teamLeadTeam?.HarassTargetId ?? 0;
			RaidCandidate? best = null;
			var bestD = long.MaxValue;
			foreach (var seen in economy)
			{
				if (!seen.Refinery || now - seen.LastSeenTick > Info.RaidRememberedMaxAgeTicks
					|| (raidRememberedTried.TryGetValue(seen.ActorId, out var tried) && seen.LastSeenTick <= tried.Seen && now < tried.RetryAt))
					continue;

				var frozen = layer.FromID(seen.ActorId);
				if (frozen == null || !frozen.IsValid || frozen.Owner != seen.Owner)
					continue;

				var cand = new RaidCandidate(seen.ActorId, seen.Location, frozen.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0, seen.LastSeenTick);
				if (seen.ActorId == assigned)
					return cand;

				var d = (World.Map.CenterOfCell(seen.Location) - aim).HorizontalLengthSquared;
				if (d < bestD || (d == bestD && best.HasValue && seen.ActorId < best.Value.TargetId))
				{
					bestD = d;
					best = cand;
				}
			}

			return best;
		}

		/// <summary>
		/// The travel step of a remembered goal; true when this step is done here. Found: from now on it is an ordinary raid. Empty is only what the seat sees: the goal
		/// is dropped for good and the raid ends through the normal release without a recon. A cell out of sight proves nothing, so the squad walks on; when the travel
		/// time runs out the raid goes home as not_verified and the sighting may be used again after the back-off (the learned incident decay).
		/// </summary>
		bool RaidRememberedTravel(SquadCA squad, RaidRun run, Actor actor, List<Actor> movers, CPos leadCell, int now)
		{
			if (run.Phase != RaidPhase.Travel)
				return false;

			var step = RaidRememberedGoal.Judge(actor != null, Player.Shroud.IsVisible(run.LastSeenCell),
				now - run.LastSeenTick, run.LaunchEtaTicks + RaidValue(RaidKey.LostRecon));

			switch (step)
			{
				case RaidRememberedStep.Found:
					run.Remembered = false;
					return false;

				case RaidRememberedStep.SeenEmpty:
					// Every sighting up to now is spent for good; only a newer sighting is a new memory.
					raidRememberedTried[run.TargetId] = (now, int.MaxValue);
					RaidAdvance(squad, run, RaidEvent.TargetLost, now);
					RaidAdvance(squad, run, RaidEvent.ReconBudgetUsed, now);
					return true;

				case RaidRememberedStep.NotVerified:
					if (raidRememberedTried.TryGetValue(run.TargetId, out var tried))
						raidRememberedTried[run.TargetId] = (tried.Seen, Math.Max(tried.RetryAt, now + RaidValue(RaidKey.IncidentDecay)));

					RaidIncident(squad, run, leadCell, now, "not_verified", false);
					return true;

				default:
					RaidTravelStep(squad, run, movers, leadCell, now);
					return true;
			}
		}
	}
}
