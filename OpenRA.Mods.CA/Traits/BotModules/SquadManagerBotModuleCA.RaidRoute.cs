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
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// RAID-ROUTE-01 S2 (row raid_route; design note 2.1/2.2): the squad manager's side of the small-squad raid, formation and counting ONLY. The squad has an inert placeholder state until S3 (route, strike, retreat).
	//  - the switch is off in code and classic and is armed only by S4; with it off no raid_route squad exists, so every count is the old count;
	//  - the pick reads only the seat's OWN idle-pool units (cost and speed from the rules, ownership, ordering state): nothing observed about an enemy;
	//  - peeled units leave the idle pool (the wave minimum counts the pool, so they stop counting toward it) and the squad type is outside the HarassCap base (ArmySquadKindOf, HarassCapAllows).
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateRaidRoute;
		int raidRouteNextTick;
		int raidRouteLastEndTick = -1;
		int raidRouteLiveBefore;
		readonly List<SquadCA> raidRouteLive = new();
		readonly List<RaidPoolUnit> raidRouteCandidates = new();
		readonly Dictionary<uint, UnitWposWrapper> raidRoutePoolById = new();

		/// <summary>raid_route: the Info switch (off in code and classic; armed in the generic blocks by S4) and the DEV row.</summary>
		internal bool RaidRouteOn => Info.UseRaidRoute && !ablateRaidRoute.Off(Player, AblationIds.RaidRoute);

		/// <summary>The played formation numbers. S2 reads the priors of the key table; S4 swaps the source for the learned snapshot.</summary>
		internal static RaidFormationParams RaidRouteFormationParams()
		{
			static int Prior(RaidRouteKey k) => RaidRouteKeys.PlayedUnits(k, RaidRouteKeys.Prior(k));
			static int PriorMilli(RaidRouteKey k) => RaidRouteKeys.PlayedMilli(k, RaidRouteKeys.Prior(k));
			return new RaidFormationParams(Prior(RaidRouteKey.StartTick), Prior(RaidRouteKey.SquadSize), PriorMilli(RaidRouteKey.ValueShare), Prior(RaidRouteKey.MaxSquadsEarly),
				Prior(RaidRouteKey.SecondSquadTick), PriorMilli(RaidRouteKey.SpeedCostExp), Prior(RaidRouteKey.CooldownTicks));
		}

		/// <summary>An idle-pool unit the small raid may take: ours, orderable, a ground mover that can shoot, not a harvester or a building, with a positive cost.</summary>
		bool RaidRouteEligible(Actor a)
		{
			if (unitCannotBeOrdered(a))
				return false;

			var info = a.Info;
			return info.HasTraitInfo<MobileInfo>() && info.HasTraitInfo<AttackBaseInfo>() && !info.HasTraitInfo<HarvesterInfo>() && !info.HasTraitInfo<BuildingInfo>() && UnitValue(a) > 0;
		}

		/// <summary>Once per RaidRouteCheckTicks (switch ON only): peel the first squad, a second one or the refill of a squad that has not left yet, by RaidRouteFormation.Pick.</summary>
		void RaidRouteFormTick(IBot bot)
		{
			if (!RaidRouteOn || !BotPeriod.CarryDue(ref raidRouteNextTick, World.WorldTick, Math.Max(1, Info.RaidRouteCheckTicks)))
				return;

			var tick = World.WorldTick;
			raidRouteLive.Clear();
			long raidPoolValue = 0;
			SquadCA oldest = null;
			foreach (var s in Squads)
			{
				if (s.Type != SquadCAType.RaidRoute || !s.IsValid)
					continue;

				raidRouteLive.Add(s);
				if (oldest == null || s.FormedTick < oldest.FormedTick)
					oldest = s;

				foreach (var u in s.Units)
					raidPoolValue += u.Actor != null ? UnitValue(u.Actor) : 0;
			}

			// The last live squad went (lost, or returned and dismissed): the cooldown runs from here.
			if (raidRouteLive.Count == 0 && raidRouteLiveBefore > 0)
				raidRouteLastEndTick = tick;

			raidRouteLiveBefore = raidRouteLive.Count;

			var p = RaidRouteFormationParams();
			if (raidRouteLive.Count == 0 && tick < p.StartTick)
				return;

			if (unitsHangingAroundTheBase.Count == 0)
				return;

			raidRouteCandidates.Clear();
			raidRoutePoolById.Clear();
			long idleValue = 0;
			foreach (var u in unitsHangingAroundTheBase)
			{
				if (u.Actor == null)
					continue;

				idleValue += UnitValue(u.Actor);
				if (!RaidRouteEligible(u.Actor))
					continue;

				var speed = u.Actor.Info.TraitInfoOrDefault<MobileInfo>()?.Speed ?? 0;
				raidRouteCandidates.Add(new RaidPoolUnit(u.Actor.ActorID, UnitValue(u.Actor), speed));
				raidRoutePoolById[u.Actor.ActorID] = u;
			}

			if (raidRouteCandidates.Count == 0)
				return;

			var firstValues = new List<int>();
			if (oldest != null)
				foreach (var u in oldest.Units)
					firstValues.Add(u.Actor != null ? UnitValue(u.Actor) : 0);

			// A squad that has not left (still in the placeholder or, from S3, its forming state) is topped up to squad_size by count; the oldest live squad is the first one.
			var refillTarget = oldest != null && oldest.FuzzyStateMachine?.CurrentState is RaidRouteIdleStateCA && oldest.Units.Count < p.SquadSize ? oldest : null;
			var state = new RaidFormationState(tick, raidRouteLive.Count, raidRouteLastEndTick, firstValues,
				refillTarget != null ? refillTarget.Units.Count : RaidRouteFormation.FormNew, refillTarget != null && ReferenceEquals(refillTarget, oldest), raidPoolValue, idleValue + raidPoolValue);
			var picked = RaidRouteFormation.Pick(p, state, raidRouteCandidates);
			if (picked.Count == 0)
				return;

			var squad = refillTarget ?? RegisterNewSquad(bot, SquadCAType.RaidRoute);
			var moved = new List<UnitWposWrapper>(picked.Count);
			foreach (var id in picked)
			{
				if (!raidRoutePoolById.TryGetValue(id, out var u))
					continue;

				squad.Units.Add(u);
				unitsHangingAroundTheBase.Remove(u);
				moved.Add(u);
			}

			LedgerClaim(ArmyDuty.Raid, nameof(RaidRouteFormTick), refillTarget != null ? "raid_route_refill" : "raid_route_squad", moved);
		}
	}
}
