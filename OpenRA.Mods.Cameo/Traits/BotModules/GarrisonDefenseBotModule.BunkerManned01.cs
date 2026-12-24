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

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class GarrisonDefenseBotModule
	{
		const string BunkerCaller = "bunker_crew";
		const int BunkerVisitTicks = 75;
		const int CrewPathLimit = 8000;
		const int CrewPathsPerVisit = 2;

		sealed class BunkerCrew
		{
			public int ReadyTick;
			public int QuietSince = -1;
			public bool Released;
			public int FirstFailedCrewRoute = -1;
#if CAMEO_DEV_LOGGING
			public int LastCrew = -1;
			public int FirstCrew = -1;
			public int Full = -1;
			public int Kills;
			public readonly Dictionary<uint, int> OccupantKills = new();
#endif
		}

		readonly Dictionary<Actor, BunkerCrew> bunkerCrews = new();
		readonly Dictionary<Actor, (Actor Bunker, int Until, bool ReturnsHome)> bunkerWalkers = new();
		readonly Dictionary<(Actor Infantry, Actor Bunker), int> bunkerRouteRetry = new();
		readonly Dictionary<ActorInfo, int> bunkerHeroWeights = new();
		readonly List<ActorInfo> queuedBunkers = [];
		readonly HashSet<ActorInfo> supplyTypes = [];
		readonly List<Actor> bunkerInfantry = [];
		readonly Dictionary<Actor, int> heroNoRouteSince = new();
		readonly HashSet<Actor> heroLongPath = [];
		IBotRegionThreatProvider[] bunkerThreat;
		IBotLearnedKnobs bunkerKnobs;
		IBotRequestUnitProduction[] bunkerRequesters;
		IBotExpansionTargetProvider bunkerFront;
		SquadManagerBotModuleCA bunkerSquads;
		AblationLatch bunkerManned;
		int nextBunkerVisit;
		int crewShare = 100;
		bool bunkerStartPending;

		public bool OwnsBunkers => Info.BunkerManned01 && !IsTraitDisabled
			&& !bunkerManned.Off(bunkerPlayer, AblationIds.BunkerManned01);

		public bool AllowsBunkerStart(ActorInfo bunker)
		{
			if (!OwnsBunkers || !BotBunkerRule.IsBunker(world.Map.Rules, bunker))
				return true;

			var leases = BotUnitLeases.Of(bunkerPlayer);
			bool CrewAvailable(ActorInfo type, int room) => supplyTypes.Any(unit => OrdinaryFor(type, unit) && BotBunkerRule.Weight(type, unit) <= room)
				|| bunkerInfantry.Any(unit => BunkerAlive(unit) && OrdinaryFor(type, unit.Info)
					&& BotBunkerRule.Weight(type, unit.Info) <= room && IdleCrewAvailable(leases, unit));

			var undermanned = false;
			foreach (var pair in bunkerCrews)
			{
				if (!BunkerAlive(pair.Key) || pair.Value.Released
					|| !BotBunkerRule.IsBunker(world.Map.Rules, pair.Key.Info)
					|| !BotBunkerRule.RouteStillBlocksStarts(world.WorldTick, pair.Value.FirstFailedCrewRoute))
					continue;

				var type = pair.Key.Info;
				var occupied = OrdinaryBunkerWeight(pair.Key);
				var desired = DesiredBunkerCrew(type);
				if (BotBunkerRule.Undermanned(desired, occupied, CrewAvailable(type,
					BotBunkerRule.OrdinaryCapacity(BotBunkerRule.Capacity(type), BunkerHeroWeight(type)) - occupied)))
				{
					undermanned = true;
					break;
				}
			}

			return BotBunkerRule.AllowsStart(bunkerStartPending || queuedBunkers.Count > 0, undermanned,
				CrewAvailable(bunker, BotBunkerRule.OrdinaryCapacity(BotBunkerRule.Capacity(bunker), BunkerHeroWeight(bunker))));
		}

		public void NoteBunkerStart(ActorInfo bunker)
		{
			if (OwnsBunkers && BotBunkerRule.IsBunker(world.Map.Rules, bunker))
				bunkerStartPending = true;
		}

		int HeroNoRouteTicks(Actor unit) => heroNoRouteSince.TryGetValue(unit, out var since) ? world.WorldTick - since : 0;

		public bool ReservesHero(Actor unit) => OwnsBunkers && BotBunkerRule.SeatTag(unit.Info) != null
			&& bunkerCrews.Keys.Any(b => BunkerAlive(b) && BotBunkerRule.Preferred(b.Info, unit.Info))
			&& BotBunkerRule.HeroAssignment(bunkerSquads?.IsBunkerHeroAttacking(unit) == true, false, false,
				HeroNoRouteTicks(unit)) == BotBunkerRule.HeroOrder.Bunker;

		bool BunkerAlive(Actor actor) => actor != null && actor.IsInWorld && !actor.IsDead && actor.Owner == bunkerPlayer;

		static IEnumerable<Actor> BunkerOccupants(Actor bunker) => bunker.TraitOrDefault<Cargo>() is { } cargo
			? cargo.Passengers : bunker.Trait<Garrisonable>().Garrisoners;

		static int BunkerWeight(Actor bunker) => bunker.TraitOrDefault<Cargo>()?.TotalWeight
			?? bunker.Trait<Garrisonable>().TotalWeight;

		int BunkerHeroWeight(ActorInfo bunker)
		{
			if (!bunkerHeroWeights.TryGetValue(bunker, out var weight))
			{
				weight = BotBunkerRule.SeatTag(bunker) == null ? 0 : world.Map.Rules.Actors.Values
					.Where(unit => BotBunkerRule.Preferred(bunker, unit)).Select(unit => BotBunkerRule.Weight(bunker, unit))
					.DefaultIfEmpty(0).Max();
				bunkerHeroWeights.Add(bunker, weight);
			}

			return weight;
		}

		static bool OrdinaryFor(ActorInfo bunker, ActorInfo infantry) => BotBunkerRule.OrdinaryCrew(bunker, infantry);

		int DesiredBunkerCrew(ActorInfo bunker)
		{
			var capacity = BotBunkerRule.Capacity(bunker);
			var ordinary = BotBunkerRule.OrdinaryCapacity(capacity, BunkerHeroWeight(bunker));
			return (ordinary * crewShare + 99) / 100;
		}

		int BunkerKnob(string key, int prior, int min, int max) => RefineryLearn.Resolve(bunkerKnobs, key, prior, min, max);

		void INotifyBuildingPlaced.BuildingPlaced(Actor self, Actor building)
		{
			if (OwnsBunkers && building.Owner == bunkerPlayer && BotBunkerRule.CrewSite(world.Map.Rules, building.Info))
			{
				bunkerCrews.TryAdd(building, new BunkerCrew { ReadyTick = world.WorldTick });
				nextBunkerVisit = world.WorldTick;
			}
		}

		void ClearMannedBunkers(IBotUnitLeases leases)
		{
			foreach (var pair in bunkerWalkers)
				BotMissionLease.EndExact(leases, pair.Key, LeaseOwner, BotLeasePurpose.Garrison);

			bunkerWalkers.Clear();
			bunkerCrews.Clear();
			bunkerRouteRetry.Clear();
			heroNoRouteSince.Clear();
			heroLongPath.Clear();
		}

		void TickMannedBunkers(IBot bot)
		{
			var now = world.WorldTick;
			if (!OwnsBunkers || now < nextBunkerVisit)
				return;

			nextBunkerVisit = now + BunkerVisitTicks;
			bunkerThreat ??= bunkerPlayer.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			bunkerKnobs ??= bunkerPlayer.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			bunkerRequesters ??= bunkerPlayer.PlayerActor.TraitsImplementing<IBotRequestUnitProduction>().ToArray();
			bunkerFront ??= bunkerPlayer.PlayerActor.TraitsImplementing<IBotExpansionTargetProvider>().FirstOrDefault();
			bunkerSquads ??= bunkerPlayer.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstOrDefault(s => !s.IsTraitDisabled);
			crewShare = BunkerKnob("bunker.crew_share_pct", 100, 25, 100);

			var leases = BotUnitLeases.Of(bunkerPlayer);
			foreach (var pair in bunkerWalkers)
			{
				if (!BunkerAlive(pair.Key) || !BunkerAlive(pair.Value.Bunker) || pair.Value.Until <= now
					|| IsInside(pair.Key) || pair.Key.IsIdle || !BotMissionLease.Renew(leases, pair.Key, LeaseOwner, BotLeasePurpose.Garrison, LeaseHeartbeatTicks()))
				{
					bunkerWalkers.Remove(pair.Key);
					BotMissionLease.EndExact(leases, pair.Key, LeaseOwner, BotLeasePurpose.Garrison);
				}
			}

			foreach (var pair in bunkerCrews)
				if (!BunkerAlive(pair.Key))
					bunkerCrews.Remove(pair.Key);

			foreach (var pair in bunkerRouteRetry)
				if (pair.Value <= now || !BunkerAlive(pair.Key.Infantry) || !BunkerAlive(pair.Key.Bunker))
					bunkerRouteRetry.Remove(pair.Key);

			foreach (var actor in world.ActorsHavingTrait<AttackGarrisoned>())
				if (BunkerAlive(actor) && BotBunkerRule.CrewSite(world.Map.Rules, actor.Info))
					bunkerCrews.TryAdd(actor, new BunkerCrew { ReadyTick = now });

			foreach (var pair in heroNoRouteSince)
				if (!BunkerAlive(pair.Key) || !bunkerCrews.Keys.Any(b => BotBunkerRule.Preferred(b.Info, pair.Key.Info)))
					heroNoRouteSince.Remove(pair.Key);
			heroLongPath.RemoveWhere(actor => !BunkerAlive(actor)
				|| (actor.Location - bunkerPlayer.HomeLocation).LengthSquared <= 36);
			queuedBunkers.Clear();
			bunkerStartPending = false;
			supplyTypes.Clear();
			foreach (var pair in world.ActorsWithTrait<ProductionQueue>())
			{
				if (!BunkerAlive(pair.Actor) || !pair.Trait.Enabled)
					continue;

				foreach (var item in pair.Trait.AllQueued())
					if (BotBunkerRule.IsBunker(world.Map.Rules, item.ActorInfo))
						queuedBunkers.Add(item.ActorInfo);

				foreach (var type in pair.Trait.BuildableItems())
					if (type.HasTraitInfo<MobileInfo>() && (type.HasTraitInfo<PassengerInfo>() || type.HasTraitInfo<GarrisonerInfo>())
						&& UnitBuilderPick.First(bunkerRequesters, type) != null)
						supplyTypes.Add(type);
			}

			bunkerInfantry.Clear();
			foreach (var infantry in world.ActorsHavingTrait<Mobile>())
				if (BunkerAlive(infantry) && (infantry.IsIdle || BotBunkerRule.SeatTag(infantry.Info) != null)
					&& (infantry.Info.HasTraitInfo<PassengerInfo>() || infantry.Info.HasTraitInfo<GarrisonerInfo>()))
					bunkerInfantry.Add(infantry);

			var pathSlots = CrewPathsPerVisit;
			var canRequest = true;
			var wanted = bunkerCrews.OrderByDescending(pair => BunkerHeroWeight(pair.Key.Info) > 0)
				.ThenByDescending(pair => bunkerThreat.MergedThreatAt(pair.Key.Location))
				.ThenBy(pair => BunkerWeight(pair.Key)).ThenBy(pair => pair.Key.ActorID);
			foreach (var (bunker, state) in wanted)
			{
				BunkerCrewObserved(bunker, state, "sample");
				var need = AssessNeed(bunker, bunkerPlayer);
				if (ReleasedRearBunker(bot, bunker, state, need))
					continue;

				if (OrdinaryBunkerWeight(bunker) >= DesiredBunkerCrew(bunker.Info))
					state.FirstFailedCrewRoute = -1;

				FillBunker(bot, leases, bunker, state, need, ref pathSlots);
				var missing = DesiredBunkerCrew(bunker.Info) - OrdinaryBunkerWeight(bunker) - PendingOrdinaryWeight(bunker);
				if (canRequest && missing > 0)
					canRequest = !RequestBunkerCrew(bot, bunker.Info, need, missing);
			}

			if (canRequest && queuedBunkers.FirstOrDefault() is { } queued)
				RequestBunkerCrew(bot, queued, GarrisonNeed.None, DesiredBunkerCrew(queued));
		}

		int OrdinaryBunkerWeight(Actor bunker)
		{
			var heroWeight = BunkerOccupants(bunker).Where(unit => BotBunkerRule.Preferred(bunker.Info, unit.Info))
				.Sum(unit => BotBunkerRule.Weight(bunker.Info, unit.Info));
			return Math.Max(0, BunkerWeight(bunker) - heroWeight);
		}

		int PendingOrdinaryWeight(Actor bunker) => bunkerWalkers
			.Where(p => p.Value.Bunker == bunker && !p.Value.ReturnsHome && !BotBunkerRule.Preferred(bunker.Info, p.Key.Info))
			.Sum(p => BotBunkerRule.Weight(bunker.Info, p.Key.Info));

		int PendingBunkerWeight(Actor bunker) => bunkerWalkers.Where(p => p.Value.Bunker == bunker && !p.Value.ReturnsHome)
			.Sum(p => BotBunkerRule.Weight(bunker.Info, p.Key.Info));

		void FillBunker(IBot bot, IBotUnitLeases leases, Actor bunker, BunkerCrew state, GarrisonNeed need, ref int pathSlots)
		{
			var info = bunker.Info;
			var capacity = BotBunkerRule.Capacity(info);
			var reserve = BunkerHeroWeight(info);
			var ordinaryCapacity = BotBunkerRule.OrdinaryCapacity(capacity, reserve);
			var ordinary = OrdinaryBunkerWeight(bunker) + PendingOrdinaryWeight(bunker);
			var pending = PendingBunkerWeight(bunker);
			var occupied = BunkerWeight(bunker) + pending;
			var wanted = WantedTypes(need);
			var nearby = reserve == 0 ? 0 : BunkerKnob("bunker.hero_path_cells", 30, 10, 60);
			var matches = bunkerInfantry.Where(unit => !bunkerWalkers.ContainsKey(unit) && !IsInside(unit))
				.Select(unit => (Unit: unit, Hero: BotBunkerRule.Preferred(info, unit.Info), Weight: BotBunkerRule.Weight(info, unit.Info)))
				.Where(p => p.Weight > 0 && (p.Hero ? bunkerSquads?.IsBunkerHeroAttacking(p.Unit) != true
					: OrdinaryFor(info, p.Unit.Info) && p.Unit.IsIdle && IdleCrewAvailable(leases, p.Unit)))
				.OrderByDescending(p => p.Hero).ThenByDescending(p => need != GarrisonNeed.None && wanted.Contains(p.Unit.Info.Name))
				.ThenBy(p => (p.Unit.Location - bunker.Location).LengthSquared).ThenBy(p => p.Unit.ActorID);

			foreach (var (unit, hero, weight) in matches)
			{
				if (pathSlots <= 0 || !BunkerAlive(unit))
					break;
				if (occupied + weight > capacity || bunkerRouteRetry.ContainsKey((unit, bunker)))
					continue;
				var canLoad = bunker.TraitOrDefault<Cargo>() is { } cargo ? cargo.CanLoad(unit) : bunker.Trait<Garrisonable>().CanLoad(unit);
				if (!canLoad)
					continue;
				if (!hero && (ordinary + weight > ordinaryCapacity || ordinary >= DesiredBunkerCrew(info)))
					continue;

				var atHome = (unit.Location - bunkerPlayer.HomeLocation).LengthSquared <= 36;
				var beyondFieldDistance = heroLongPath.Contains(unit) || (unit.Location - bunker.Location).LengthSquared > nearby * nearby;
				// A hero released after repeated misses still gets a periodic route check when not in combat.
				var farHero = hero && BotBunkerRule.HeroAssignment(false, atHome, beyondFieldDistance, 0) == BotBunkerRule.HeroOrder.Home;
				var home = farHero ? BunkerHomeCell(unit) : bunker.Location;
				if (home is not { } target)
				{
					heroNoRouteSince.TryAdd(unit, world.WorldTick);
					bunkerRouteRetry[(unit, bunker)] = world.WorldTick + 3 * BunkerVisitTicks;
					continue;
				}

				var route = CrewRoute(unit, target, farHero ? null : bunker);
				pathSlots--;
				if (route.Status != SafeRouteCA.Status.Found)
				{
					if (route.Status is SafeRouteCA.Status.NoPath or SafeRouteCA.Status.Overrun)
					{
						if (hero)
							heroNoRouteSince.TryAdd(unit, world.WorldTick);
						else if (state.FirstFailedCrewRoute < 0)
							state.FirstFailedCrewRoute = world.WorldTick;
					}

					bunkerRouteRetry[(unit, bunker)] = world.WorldTick + 3 * BunkerVisitTicks;
					continue;
				}

				if (hero)
				{
					heroNoRouteSince.Remove(unit);
					if (!farHero && !atHome && route.Path.Count - 1 > nearby)
					{
						heroLongPath.Add(unit);
						continue;
					}
				}

				if (!hero)
					state.FirstFailedCrewRoute = -1;

				var admitted = bunkerSquads != null
					? bunkerSquads.TryTakeBunkerCrew(unit, LeaseOwner, LeaseHeartbeatTicks(), hero)
					: BotMissionLease.Begin(leases, unit, LeaseOwner, BotLeasePurpose.Garrison, LeaseHeartbeatTicks());
				if (!admitted)
					continue;

				var queued = false;
				for (var i = 1; i < route.Path.Count - 1; i++)
				{
					var incoming = route.Path[i] - route.Path[i - 1];
					var outgoing = route.Path[i + 1] - route.Path[i];
					if (incoming == outgoing)
						continue;

					bot.QueueOrder(new Order("Move", unit, Target.FromCell(world, route.Path[i]), queued));
					queued = true;
				}

				if (farHero)
				{
					bot.QueueOrder(new Order("Move", unit, Target.FromCell(world, target), queued));
				}
				else
				{
					bot.QueueOrder(new Order(bunker.TraitOrDefault<Cargo>() != null ? "EnterTransport" : "EnterGarrison",
						unit, Target.FromActor(bunker), queued));
					occupied += weight;
					if (!hero)
						ordinary += weight;
				}

				bunkerWalkers[unit] = (bunker, world.WorldTick + LeaseHeartbeatTicks() * 2, farHero);
			}
		}

		CPos? BunkerHomeCell(Actor unit)
		{
			var home = bunkerPlayer.HomeLocation;
			var mobile = unit.Trait<IPositionable>();
			return world.Map.FindTilesInCircle(home, 5)
				.Where(cell => world.Map.Contains(cell) && mobile.CanEnterCell(cell, null, BlockedByActor.All))
				.OrderBy(cell => (cell - home).LengthSquared).ThenBy(cell => cell.Y).ThenBy(cell => cell.X)
				.Select(cell => (CPos?)cell).FirstOrDefault();
		}

		SafeRouteCA.Result CrewRoute(Actor infantry, CPos target, Actor blocker)
		{
			var mobile = infantry.Trait<Mobile>();
			return SafeRouteCA.For(bunkerPlayer).Find(new SafeRouteCA.Request(world.WorldTick, BunkerCaller, 0,
				CrewPathsPerVisit, CrewPathLimit,
				cell => BotBunkerRule.ApproachCost(bunkerThreat.MergedThreatAt(cell),
					blocker == null ? long.MaxValue : (cell - target).LengthSquared),
				cost => mobile.PathFinder.FindPathToTargetCell(infantry, new[] { infantry.Location }, target,
					BlockedByActor.Immovable, customCost: cost, ignoreActor: blocker, laneBias: false)));
		}

		bool IdleCrewAvailable(IBotUnitLeases leases, Actor unit) =>
			!BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner) || bunkerSquads?.CanSpareBunkerCrew(unit) == true;

		bool RequestBunkerCrew(IBot bot, ActorInfo bunker, GarrisonNeed need, int shortfall)
		{
			if (shortfall <= 0)
				return false;

			var wanted = WantedTypes(need);
			var type = supplyTypes.Where(unit => OrdinaryFor(bunker, unit)).OrderByDescending(unit => need != GarrisonNeed.None && wanted.Contains(unit.Name))
				.ThenBy(unit => unit.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? int.MaxValue)
				.ThenBy(unit => unit.Name, StringComparer.Ordinal).FirstOrDefault();
			var requester = type == null ? null : UnitBuilderPick.First(bunkerRequesters, type);
			if (requester == null)
				return false;

			var weight = BotBunkerRule.Weight(bunker, type);
			var leases = BotUnitLeases.Of(bunkerPlayer);
			var available = bunkerInfantry.Count(unit => unit.Info == type && !bunkerWalkers.ContainsKey(unit)
				&& IdleCrewAvailable(leases, unit));
			var inFlight = requester.RequestedProductionCount(bot, type.Name);
			if ((available + inFlight) * weight >= shortfall)
				return false;

			requester.RequestUnitProduction(bot, type.Name);
			return true;
		}

		bool ReleasedRearBunker(IBot bot, Actor bunker, BunkerCrew state, GarrisonNeed need)
		{
			var front = bunkerFront?.CrawlFrontierAnchor;
			var rear = BunkerHeroWeight(bunker.Info) == 0 && front.HasValue
				&& (front.Value - bunker.Location).LengthSquared > 24 * 24
				&& (bunkerPlayer.HomeLocation - bunker.Location).LengthSquared <= 12 * 12;
			if (!rear || bunkerThreat.MergedThreatAt(bunker.Location) > 0 || need != GarrisonNeed.None)
			{
				state.QuietSince = -1;
				state.Released = false;
				return false;
			}

			if (state.QuietSince < 0)
				state.QuietSince = world.WorldTick;
			if (state.Released || world.WorldTick - state.QuietSince < BunkerKnob("bunker.rear_release_ticks", 1500, 250, 6000))
				return state.Released;

			if (BunkerWeight(bunker) > 0)
			{
				if (bunker.TraitOrDefault<Cargo>() is { } cargo)
				{
					if (!cargo.CanUnload())
						return false;

					bot.QueueOrder(new Order("Unload", bunker, false));
				}
				else if (!RequestBuildingUnload(bot, bunkerPlayer, bunker))
					return false;
			}

			state.Released = true;
			BunkerCrewObserved(bunker, state, "released");
			return true;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void BunkerCrewObserved(Actor bunker, BunkerCrew state, string action)
		{
#if CAMEO_DEV_LOGGING
			var weight = BunkerWeight(bunker);
			var now = world.WorldTick;
			foreach (var passenger in BunkerOccupants(bunker))
			{
				var kills = passenger.TraitOrDefault<GainsExperience>()?.Kills ?? 0;
				if (state.OccupantKills.TryGetValue(passenger.ActorID, out var previous))
					state.Kills += Math.Max(0, kills - previous);

				state.OccupantKills[passenger.ActorID] = kills;
			}

			if (weight > 0 && state.FirstCrew < 0)
				state.FirstCrew = now;
			if (weight >= BotBunkerRule.Capacity(bunker.Info) && state.Full < 0)
				state.Full = now;
			if (action == "sample" && state.LastCrew == weight && now % 1500 >= BunkerVisitTicks)
				return;

			state.LastCrew = weight;
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", now, "garrison_defence")
				.Int("seat", Array.IndexOf(world.Players, bunkerPlayer)).Str("topic", "bunker_manned")
				.Str("action", action).Long("bunker", bunker.ActorID).Str("type", bunker.Info.Name)
				.Int("placed", state.ReadyTick).Int("first_crew", state.FirstCrew).Int("full", state.Full)
				.Int("empty_ticks", (state.FirstCrew < 0 ? now : state.FirstCrew) - state.ReadyTick)
				.Int("crew", weight).Int("kills", state.Kills));
#endif
		}
	}

}
