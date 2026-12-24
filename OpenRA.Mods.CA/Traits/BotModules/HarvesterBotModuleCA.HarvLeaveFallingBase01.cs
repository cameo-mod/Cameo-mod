#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers and Contributors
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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string HarvLeaveFallingBase01 = "harv_leave_falling_base_01";
	}

	public partial class HarvesterBotModuleCA : INotifyKilled
	{
		const int WithdrawInterval = 25;
		const int WithdrawLossAge = 750;
		const int WithdrawSearchWait = 100;
		const int WithdrawRouteCells = 800;
		const int WithdrawTargetCount = 12;
		const int WithdrawRetryGap = 2 * HarvReturnWireGrace;
		static readonly BitSet<TargetableType> WithdrawGround = new("Ground");

		readonly record struct Withdrawal(CPos Loss, int Killed, int End = 0);
		readonly record struct WithdrawAttempt(int Region, int ProbeSince, int Rank = 0, bool Fallback = false, bool Exhausted = false,
			int Sends = 0, int SentAt = 0, int SentUntil = 0, CPos Destination = default, bool Arrived = false, bool Released = false);
		readonly record struct WithdrawTarget(CPos Cell, Actor Dock, int Risk);
		readonly SortedDictionary<int, Withdrawal> withdrawRegions = new();
		readonly Dictionary<uint, WithdrawAttempt> withdrawAttempts = new();
		AblationLatch ablateHarvWithdraw;
		int nextWithdrawTick;
		int inspectWithdrawRegion = -1;

		bool HarvWithdrawOn => Info.HarvLeaveFallingBase && HarvSafeReturnBOn
			&& !ablateHarvWithdraw.Off(player, AblationIds.HarvLeaveFallingBase01);

		bool HarvWithdrawRouting(Actor actor)
		{
			if (!HarvWithdrawOn || !withdrawAttempts.TryGetValue(actor.ActorID, out var attempt) || attempt.Sends == 0
				|| attempt.Released || world.WorldTick >= attempt.SentUntil)
				return false;

			var arrived = attempt.Arrived || actor.Location == attempt.Destination;
			var released = HarvWithdrawCA.IdleRelease(world.WorldTick, attempt.SentAt, HarvReturnWireGrace, actor.IsIdle);
			if (arrived != attempt.Arrived || released)
				withdrawAttempts[actor.ActorID] = attempt with { Arrived = arrived, Released = released };

			return !released;
		}

		void ClearWithdrawAttempts(int region)
		{
			foreach (var pair in withdrawAttempts.Where(p => p.Value.Region == region).ToArray())
				withdrawAttempts.Remove(pair.Key);
		}

		void INotifyKilled.Killed(Actor actor, AttackInfo attack)
		{
			if (!HarvWithdrawOn || actor.Owner != player || resourceMapModule == null
				|| !actor.Info.HasTraitInfo<BuildingInfo>())
				return;

			harvReturnOrders ??= player.PlayerActor.TraitOrDefault<HarvRegionOrders>();
			var region = harvReturnOrders?.RegionAt(actor.Location) ?? -1;
			if (region < 0)
				return;

			var now = world.WorldTick;
			var old = withdrawRegions.GetValueOrDefault(region);
			if (old.End > now)
				return;

			if (old.End > 0)
				ClearWithdrawAttempts(region);

			withdrawRegions[region] = new(actor.Location, now);
		}

		bool HarvWithdrawTick(IBot bot, int now, bool usedSearch)
		{
			if (!HarvWithdrawOn || withdrawRegions.Count == 0 || now < nextWithdrawTick)
				return false;

			nextWithdrawTick = now + WithdrawInterval;
			var key = withdrawRegions.Keys.FirstOrDefault(k => k > inspectWithdrawRegion, -1);
			if (key < 0)
				key = withdrawRegions.Keys.First();
			inspectWithdrawRegion = key;

			var breach = withdrawRegions[key];
			var deadline = HarvWithdrawCA.Deadline(breach.Killed, WithdrawLossAge);
			if (now >= deadline)
			{
				withdrawRegions.Remove(key);
				ClearWithdrawAttempts(key);
				return false;
			}

			threatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			var seen = WithdrawRisk(breach.Loss);
			if (!HarvWithdrawCA.Falling(now, breach.Killed, WithdrawLossAge, seen, WithdrawCover(breach.Loss)))
				return false;

			if (breach.End == 0)
			{
				breach = breach with { End = deadline };
				withdrawRegions[key] = breach;
			}

			if (harvReturnOrders.FallingEnds(key) != breach.End)
			{
				bot.QueueOrder(HarvRegionOrders.FallingOrder(player.PlayerActor, key, breach.End));
				return false;
			}

			if (usedSearch)
				return false;

			HarvesterTraitWrapper next = null;
			var value = 0;
			var sourceRisk = 0;
			foreach (var (actor, harv) in harvesters)
			{
				if (unitCannotBeOrdered(actor) || actor.Owner != player || actor.Info.HasTraitInfo<BaseSpawnerSlaveInfo>()
					|| harv.Mobile.IsTraitDisabled || harv.Mobile.IsTraitPaused || HarvRegionOrders.InDockSequence(actor)
					|| harvReturnOrders.TryTrip(actor.ActorID, out _)
					|| harvReturnOrders.RegionAt(actor.Location) != key)
					continue;

				if (HarvWithdrawRouting(actor))
					continue;

				if (withdrawAttempts.TryGetValue(actor.ActorID, out var attempt) && attempt.Region == key
					&& (attempt.Exhausted || attempt.Sends > 0 && (!actor.IsIdle || attempt.Arrived
						|| actor.Location == attempt.Destination || !HarvWithdrawCA.CanRetry(now, attempt.SentAt, WithdrawRetryGap, attempt.Sends))))
					continue;

				var risk = WithdrawRisk(actor.Location);
				var price = HarvesterValueOf(actor.Info.Name);
				if (!HarvWithdrawCA.Preferred(price, actor.ActorID, value, next?.Actor.ActorID ?? uint.MaxValue, risk))
					continue;

				next = harv;
				value = price;
				sourceRisk = risk;
			}

			return next != null && WithdrawTruck(bot, key, breach, next, sourceRisk, now);
		}

		int WithdrawRisk(CPos cell) => Math.Max(0, threatProviders.MergedRecentThreatAt(cell, WithdrawLossAge));

		long WithdrawCover(CPos cell)
		{
			long cover = 0;
			foreach (var actor in world.FindActorsInCircle(world.Map.CenterOfCell(cell), WDist.FromCells(8)))
			{
				if (actor.Owner != player || !actor.IsInWorld || actor.IsDead || actor.Info.HasTraitInfo<AircraftInfo>())
					continue;

				var armed = false;
				foreach (var attack in actor.TraitsImplementing<AttackBase>())
				{
					if (!attack.IsTraitDisabled && attack.Armaments.Any(a => !a.IsTraitDisabled && a.Weapon.IsValidTarget(WithdrawGround)
						&& a.Weapon.Warheads.Any(w => w is DamageWarhead damage && damage.Damage > 0)))
					{
						armed = true;
						break;
					}
				}

				if (armed)
					cover += actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			}

			return cover;
		}

		bool WithdrawTruck(IBot bot, int region, Withdrawal breach, HarvesterTraitWrapper harv, int sourceRisk, int now)
		{
			var truck = harv.Actor;
			if (sourceRisk <= 0 || harv.Mobile.PathFinder is not PathFinder finder)
				return false;

			if (!withdrawAttempts.TryGetValue(truck.ActorID, out var attempt) || attempt.Region != region)
				withdrawAttempts[truck.ActorID] = attempt = new(region, now);

			var fallback = now - attempt.ProbeSince >= WithdrawSearchWait;
			var from = harv.Mobile.ToCell;
			var docks = new List<WithdrawTarget>();
			foreach (var refinery in refineries.Actors)
			{
				if (refinery.Owner != player || !refinery.IsInWorld || refinery.IsDead)
					continue;

				foreach (var dock in refinery.TraitsImplementing<IDockHost>())
				{
					var cell = world.Map.CellContaining(dock.DockPosition);
					var field = harvReturnOrders.RegionAt(cell);
					if (field < 0 || field == region || harvReturnOrders.FallingEnds(field) > now
						|| !dock.IsEnabledAndInWorld || !harv.DockClientManager.CanDockAt(refinery, dock, false, true)
						|| !finder.PathMightExistForLocomotorBlockedByImmovable(harv.Mobile.Locomotor, from, cell))
						continue;

					var risk = WithdrawRisk(cell);
					if (HarvWithdrawCA.Safer(risk, sourceRisk))
						docks.Add(new(cell, refinery, risk));
				}
			}

			if (fallback)
				foreach (var cell in world.Map.FindTilesInAnnulus(from, 2, 6))
				{
					if (!harv.Mobile.CanEnterCell(cell, check: BlockedByActor.Immovable) || !harv.Mobile.CanStayInCell(cell)
						|| !finder.PathMightExistForLocomotorBlockedByImmovable(harv.Mobile.Locomotor, from, cell))
						continue;

					var risk = WithdrawRisk(cell);
					if (HarvWithdrawCA.Safer(risk, sourceRisk))
						docks.Add(new(cell, null, risk));
				}

			if (docks.Count == 0)
			{
				if (fallback)
					withdrawAttempts[truck.ActorID] = attempt with { Exhausted = true };
				return false;
			}

			// Prove one risk band at a time so a shorter but riskier route does not win.
			var groups = docks.OrderBy(x => x.Risk).ThenBy(x => x.Dock == null)
				.ThenBy(x => (x.Cell - from).LengthSquared).ThenByDescending(x => (x.Cell - breach.Loss).LengthSquared)
				.ThenBy(x => x.Cell.Bits).ThenBy(x => x.Dock?.ActorID ?? uint.MaxValue)
				.GroupBy(x => x.Risk).SelectMany(g => g.Chunk(WithdrawTargetCount)).ToArray();
			var rank = attempt.Fallback == fallback ? Math.Min(attempt.Rank, groups.Length - 1) : 0;
			var targets = groups[rank];
			int Cost(CPos cell)
			{
				var risk = WithdrawRisk(cell);
				return !fallback && cell != from && risk > sourceRisk ? PathGraph.PathCostForInvalidPath : Math.Min(500, risk / 20);
			}

			var route = SafeRouteCA.For(player).Find(new SafeRouteCA.Request(now, "harv_falling_base", 0, 1, WithdrawRouteCells,
				Cost,
				cost => finder.FindPathToTargetCells(truck, from, targets.Select(t => t.Cell), BlockedByActor.Immovable,
					cost, laneBias: false)));

			if (route.Status == SafeRouteCA.Status.Deferred)
				return true;

			if (route.Status != SafeRouteCA.Status.Found || route.Path.Count < 2 || route.Path.Count > HarvRegionOrders.MaxWithdrawRoute)
			{
				// Start the fallback at the least-dangerous band; later visits may try another band.
				var nextRank = fallback || rank + 1 < groups.Length ? rank + 1 : 0;
				withdrawAttempts[truck.ActorID] = attempt with
				{
					Rank = nextRank,
					Fallback = fallback,
					Exhausted = fallback && nextRank >= groups.Length,
				};
				return true;
			}

			var end = route.Path[^1];
			var choice = Array.FindIndex(targets, t => t.Cell == end);
			if (choice >= 0 && HarvestOrderMayIssue(truck))
			{
				var dst = targets[choice];
				bot.QueueOrder(HarvRegionOrders.WithdrawOrder(player.PlayerActor, truck, region, dst.Dock, route.Path, breach.End));
				withdrawAttempts[truck.ActorID] = attempt with
				{
					Sends = attempt.Sends + 1,
					SentAt = now,
					SentUntil = breach.End,
					Destination = end,
					Arrived = false,
					Released = false,
				};
				HarvReturnDestination(truck, end, dst.Dock == null ? "falling_base_clear" : "falling_base_dock");
			}

			return true;
		}
	}

	public static class HarvWithdrawCA
	{
		public static int Deadline(int killed, int age) => killed + age;

		public static bool IdleRelease(int now, int sentAt, int grace, bool idle) =>
			idle && (long)now - sentAt >= grace;

		public static bool CanRetry(int now, int sentAt, int gap, int sends) =>
			sends == 1 && (long)now - sentAt >= gap;

		public static bool Safer(int risk, int sourceRisk) => risk < sourceRisk;

		public static bool Falling(int now, int killed, int age, int armedEnemy, long ownCover) =>
			killed <= now && now < Deadline(killed, age) && armedEnemy > 0 && armedEnemy > ownCover;

		public static bool Preferred(int value, uint actor, int bestValue, uint bestActor, int sourceRisk) =>
			sourceRisk > 0 && value > 0 && (value > bestValue || value == bestValue && actor < bestActor);
	}
}
