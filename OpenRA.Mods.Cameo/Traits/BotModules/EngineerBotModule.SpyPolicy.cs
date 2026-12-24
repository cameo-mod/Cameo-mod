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
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using BotRng = OpenRA.Mods.CA.BotRng;
using RepairDispatch = OpenRA.Mods.CA.Traits.BotModules.Squads.RepairDispatch;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModule : IInfiltrationPayoff, IInfiltratorRoute
	{
		OpenRA.Mods.Cameo.Traits.ModularBot spyIssuer;
		uint lastSpy;
		SpyBid[] spyBid;
		Actor exitObjective;
		SpyProbe deferredExit;

		sealed class SpyProbe
		{
			public SpyBid Bid;
			public CPos From, To;
			public List<CPos> Path;
			public Func<CPos, bool> ObjectiveLethal;
			public int Tick;
			public bool Retried;
		}

		public static bool SpyProbeCurrent(int recorded, int now, CPos start, CPos destination, CPos current, CPos target) =>
			(long)now == (long)recorded + 1 && start == current && destination == target;

		// Public rules only. A building's cost ranks opportunities, never its owner's balance.
		public static int SpyScore(BitSet<TargetableType> matching, int cost) =>
			matching.Contains("SpyInfiltrate") || matching.Contains("TechStealerInfiltrate") ? Math.Max(0, cost) : 0;

		bool IInfiltrationPayoff.TryValue(Actor objective, BitSet<TargetableType> matching, out int value)
		{
			value = VisibleEnemy(objective, player) && objective.TraitsImplementing<INotifyInfiltrated>().Any()
				? SpyScore(matching, CostOf(objective)) : 0;
			return value > 0;
		}

		bool IInfiltrationPayoff.Exclusive(Actor mover)
		{
			if (mover == null || IsGone(mover) || spyIssuer == null || mover == sneakMover ||
				assigned.ContainsKey(mover) || stuckUntil.ContainsKey(mover) || RepairDispatch.IsBusy(mover) ||
				BotUnitLeases.Of(player) is not BotUnitLeaseRegistry registry || !registry.StrictTransportOrdersOn || !registry.IdlePoolLeaseOn ||
				sneakManager is not IBotDutyView duties || !duties.OneIssuerOn || duties.TryGetDuty(mover, out _) ||
				spyIssuer.HasOtherSpyWork(mover))
				return false;

			IBotUnitLeases leases = registry;
			return leases.IsMigratedLane("ScoutBotModule") && leases.IsMigratedLane("CratePickupBotModule") &&
				leases.IsMigratedLane("GarrisonContestBotModule") && leases.IsMigratedLane("LoadCargoBotModuleAS") &&
				leases.IsMigratedLane("LoadGarrisonerBotModuleCA");
		}

		internal static bool TaggedSpyOrder(Order order) => spyOrders != null && spyOrders.TryGetValue(order, out _);

		// One rotating idle mover, one best fresh bid, no mover x target list.
		IReadOnlyList<SpyBid> IInfiltrationPayoff.CurrentBids
		{
			get
			{
#if CAMEO_DEV_LOGGING
				using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("spy_bid");
#endif
				if (!RememberOn || player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation == null)
					return null;

				if (sneakManager == null || sneakManager.IsTraitDisabled)
					sneakManager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstOrDefault(m => !m.IsTraitDisabled);

				var now = world.WorldTick;
				spyBid ??= new SpyBid[1];
				spyBid[0] = default;
				if (deferredExit != null && now == deferredExit.Tick + 1)
				{
					spyBid[0] = deferredExit.Bid with { Tick = now };
					return spyBid;
				}

				Actor mover = null;
				var leases = BotUnitLeases.Of(player);
				foreach (var a in world.ActorsHavingTrait<Infiltrates>())
				{
					if (a.Owner != player || IsGone(a) || !a.IsIdle || a.Info.HasTraitInfo<CapturesInfo>() ||
						a.Info.HasTraitInfo<RepairsBridgesInfo>() || a.TraitOrDefault<Mobile>() == null ||
						!a.TraitsImplementing<Infiltrates>().Any(t => !t.IsTraitDisabled && SpyScore(t.Info.Types, 1) > 0) ||
						leases.LeaseOf(a) != null || !spyPayoff.Exclusive(a))
						continue;

					if (mover == null || unchecked(a.ActorID - lastSpy - 1u) < unchecked(mover.ActorID - lastSpy - 1u))
						mover = a;
				}

				if (mover == null)
					return null;

				lastSpy = mover.ActorID;
				var best = 0;
				Actor target = null;
				foreach (var t in world.ActorsHavingTrait<INotifyInfiltrated>())
				{
					if (!CanEnterSpy(mover, t, out var types) || spyRetries?.Waiting(t.ActorID, now) == true ||
						!spyPayoff.TryValue(t, types, out var score) ||
						!InfiltrationRules.Better(score, lastSpy, t.ActorID, best, lastSpy, target?.ActorID ?? 0))
						continue;

					best = score;
					target = t;
				}

				if (target == null)
					return null;

				Actor source = null;
				if (mover.EffectiveOwner?.Disguised != true && mover.TraitOrDefault<Disguise>() != null)
					foreach (var candidate in world.FindActorsInCircle(target.CenterPosition, Info.EnemyAvoidanceRadius))
						if (CanDisguise(mover, candidate) && (source == null || candidate.ActorID < source.ActorID))
							source = candidate;

				spyBid[0] = new SpyBid(mover, target, source, now);
				return spyBid;
			}
		}

		bool SpyLegSafe(List<CPos> path, CPos end, Func<CPos, bool> lethal) =>
			path != null && lethal != null && SneakRouteAccepts(path, 0, end, Info.ApproachCells,
				ExposedLimitNow(), sneakManager.EngineerSneakExposure, lethal);

		bool IInfiltratorRoute.TryRoute(Actor mover, Locomotor locomotor, Actor target,
			out IReadOnlyList<CPos> waypoints, out string refusal)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("spy_entry");
#endif
			waypoints = null;
			refusal = "no_approach";
			exitObjective = null;
			var saved = deferredExit;
			deferredExit = null;
			if (!CanEnterSpy(mover, target, out _) || mover.TraitOrDefault<Mobile>()?.Locomotor != locomotor ||
				!RememberOn || sneakManager == null || sneakManager.IsTraitDisabled)
				return false;

			var end = target.Location;
			var lethal = SneakKnownLethal(end);
			if (lethal == null)
				return false;

			List<CPos> path;
			if (saved != null && saved.Bid.Mover == mover && saved.Bid.Objective == target &&
				SpyProbeCurrent(saved.Tick, world.WorldTick, saved.From, saved.To, mover.Location, end))
				path = saved.Path;
			else
			{
				saved = null;
				var rng = BotRng.For(player, AblationIds.Infiltrate);
				var lane = sneakManager.EngineerRoute(mover, new SquadManagerBotModuleCA.EngineerJourney(n => rng.Next(n)), end);
				var rear = SneakRearAnchor(lane, end);
				if (!rear.HasValue)
					return false;

				var prior = RouteBudgetOverruns;
				path = SafeRoute(mover, target, "spy", rear, lethal);
				if (path == null)
				{
					refusal = SpyRouteReason(prior);
					return false;
				}
			}

			refusal = "exposed";
			if (!SpyLegSafe(path, end, lethal))
				return false;

			exitObjective = target;
			var points = SneakWaypoints(path, Info.RouteWaypointSpacing, Info.ApproachCells, end);
			if (points.Count == 0)
				points.Add(path[^1]);
			waypoints = points;
			deferredExit = new SpyProbe { Retried = saved != null, Tick = world.WorldTick, From = mover.Location, To = end, Path = path, ObjectiveLethal = lethal,
				Bid = new SpyBid(mover, target, spyMission != null ? spyMission.Source : spyBid?[0].DisguiseSource, world.WorldTick) };
			refusal = null;
			return true;
		}

		string SpyRouteReason(int prior) => !RouteRefused ? "no_route" :
			prior != RouteBudgetOverruns ? "deferred:expansion_budget" : "deferred:call_cap";

		bool IInfiltratorRoute.TrySafeExit(Actor mover, Locomotor locomotor, CPos approach, CPos home, out string refusal)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("spy_exit");
#endif
			var target = exitObjective;
			exitObjective = null;
			var probe = deferredExit;
			deferredExit = null;
			refusal = "no_exit";
			if (probe == null || probe.Bid.Mover != mover || probe.Path[^1] != approach || home != initialBaseCenter ||
				mover.TraitOrDefault<Mobile>()?.Locomotor != locomotor || !CanEnterSpy(mover, target, out _))
				return false;

			// The search and acceptance test share the same objective fringe in both directions.
			var lethal = probe.ObjectiveLethal;
			var homeLethal = SneakKnownLethal(home);
			if (lethal == null || homeLethal == null)
				return false;

			var prior = RouteBudgetOverruns;
			var path = SafeRoute(mover, target, "spy_exit", home, lethal, approach);
			if (path == null)
			{
				refusal = SpyRouteReason(prior);
				if (!probe.Retried && refusal == "deferred:call_cap")
					deferredExit = probe;
				return false;
			}

			if (!SpyLegSafe(path, target.Location, lethal) || homeLethal(path[^1]))
				return false;

			refusal = null;
			return true;
		}
	}
}
