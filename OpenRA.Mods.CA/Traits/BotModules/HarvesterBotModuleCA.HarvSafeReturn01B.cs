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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string HarvSafeReturn01B = "harv_safe_return_01b";
	}

	public partial class HarvesterBotModuleCA
	{
		const string HarvSafeReturnWaitKnob = "harv.safe_return_wait_ticks";
		const int HarvReturnRetryTicks = 125;
		const int HarvReturnWireGrace = 75;
		const int HarvVisibleClosureTicks = 750;
		const int HarvReturnSightInterval = 25;
		const int HarvPilotProbeRetryTicks = 15;

		readonly record struct HarvReturnWait(int Since, int Minimum, int ProbeAfter = 0);
		readonly record struct HarvReturnFailed(CPos Source, Locomotor Locomotor, int Region);
		readonly record struct HarvReturnPending(Actor Truck, HarvReturnFailed Key, CPos From, int Deadline);

		readonly Queue<int2> harvReturnStamps = new();
		readonly HashSet<int2> harvReturnTracked = new();
		readonly Dictionary<int2, int> harvReturnWire = new();
		readonly Dictionary<int2, (int Next, bool Seen)> harvReturnSight = new();
		readonly Dictionary<Actor, HarvReturnWait> harvReturnWait = new();
		readonly Dictionary<HarvReturnFailed, int> harvReturnFailed = new();
		readonly Dictionary<int, long> harvReturnRegionScores = new();
		readonly List<CPos> harvReturnBestCells = new();
		readonly List<Actor> harvReturnFinished = new();
		AblationLatch ablateHarvSafeReturnB;
		HarvReturnPending? harvReturnPending;
		HarvRegionOrders harvReturnOrders;
		int harvReturnNextPilot;
		int harvReturnPruneTick;

		bool HarvSafeReturnBOn => Info.HarvSafeReturnB && HarvSafeReturnAOn
			&& !ablateHarvSafeReturnB.Off(player, AblationIds.HarvSafeReturn01B);

		void HarvReturnStamp(int2 region)
		{
			if (HarvSafeReturnBOn && harvReturnTracked.Add(region))
				harvReturnStamps.Enqueue(region);
		}

		void HarvReturnTick(IBot bot, bool searchedForResources)
		{
			if (!HarvSafeReturnBOn)
				return;

			harvReturnOrders ??= player.PlayerActor.TraitOrDefault<HarvRegionOrders>();
			if (harvReturnOrders == null)
				return;

			var now = world.WorldTick;
			var scans = Math.Min(2, harvReturnStamps.Count);
			for (var i = 0; i < scans; i++)
				HarvReturnRefreshStamp(bot, harvReturnStamps.Dequeue(), now);

			searchedForResources |= HarvWithdrawTick(bot, now, searchedForResources);

			if (harvReturnPending is { } pending)
			{
				var current = pending.Truck.CurrentActivity as FindAndDeliverResources;
				if (pending.Truck.Owner == player && !pending.Truck.IsDead && pending.Truck.IsInWorld
					&& current?.LastHarvestedCell is { } selected
					&& (pending.Truck.Location != pending.From || pending.Truck.Location == selected && current.ChildActivity is HarvestResource)
					&& harvReturnOrders.RegionAt(selected) == pending.Key.Region
					&& harvReturnOrders.TryTrip(pending.Truck.ActorID, out var granted) && granted.Region == pending.Key.Region)
				{
					harvReturnNextPilot = now + HarvReturnRetryTicks;
					harvReturnWait.Remove(pending.Truck);
					harvReturnPending = null;
				}
				else if (now >= pending.Deadline || pending.Truck.Owner != player || pending.Truck.IsDead || !pending.Truck.IsInWorld)
				{
					if (pending.Truck.Owner == player && pending.Truck.IsInWorld && !pending.Truck.IsDead)
						bot.QueueOrder(HarvRegionOrders.TripOrder(player.PlayerActor, pending.Truck, pending.Key.Region, 0));

					harvReturnFailed[pending.Key] = now + HarvReturnRetryTicks;
					harvReturnPending = null;
				}
			}

			if (!harvReturnOrders.HasClosures)
			{
				harvReturnWait.Clear();
				harvReturnFailed.Clear();
				return;
			}

			if (now >= harvReturnPruneTick)
			{
				foreach (var pair in harvReturnFailed.Where(p => p.Value <= now).ToArray())
					harvReturnFailed.Remove(pair.Key);
				harvReturnPruneTick = now + HarvReturnRetryTicks;
			}

			var workers = 0;
			HarvesterTraitWrapper next = null;
			var oldest = int.MaxValue;
			foreach (var (actor, harv) in harvesters)
			{
				if (unitCannotBeOrdered(actor) || actor.Owner != player || actor.Info.HasTraitInfo<BaseSpawnerSlaveInfo>())
					continue;

				workers++;
				if (!harv.Harvester.IsEmpty || !(actor.CurrentActivity == null || actor.CurrentActivity is FindAndDeliverResources { LastSearchFailed: true }))
					continue;

				if (harvReturnOrders.TryTrip(actor.ActorID, out _))
					continue;

				if (!harvReturnWait.TryGetValue(actor, out var wait))
				{
					ResolveHarvSafeKnobs();
					var minimum = RefineryLearn.Resolve(harvSafeKnobs, HarvSafeReturnWaitKnob, Info.HarvSafeReturnWaitTicks, 250, 2250);
					harvReturnWait[actor] = wait = new HarvReturnWait(now, minimum);
				}

				if (now >= wait.ProbeAfter && HarvReturnWaitReady(wait.Since, wait.Minimum, now) && (wait.Since < oldest
					|| wait.Since == oldest && (next == null || actor.ActorID < next.Actor.ActorID)))
				{
					oldest = wait.Since;
					next = harv;
				}
			}

			foreach (var (actor, _) in harvReturnWait)
				if (unitCannotBeOrdered(actor) || actor != harvReturnPending?.Truck &&
					actor.CurrentActivity is not (null or FindAndDeliverResources { LastSearchFailed: true }))
					harvReturnFinished.Add(actor);

			foreach (var actor in harvReturnFinished)
				harvReturnWait.Remove(actor);
			harvReturnFinished.Clear();

			if (!searchedForResources && harvReturnPending == null && now >= harvReturnNextPilot
				&& harvReturnOrders.Trips < HarvReturnPilotLimit(workers) && next is { } candidate && !RebuyHoldOn())
				HarvReturnChoosePilot(bot, candidate, now);
		}

		public static bool HarvReturnWaitReady(int since, int wait, int now) => now - since >= Math.Clamp(wait, 250, 2250);

		public static int HarvReturnPilotLimit(int trucks) => trucks == 1 ? 1 : Math.Clamp(trucks - 1, 0, HarvRegionOrders.MaxTrips);

		void HarvReturnRefreshStamp(IBot bot, int2 key, int now)
		{
			var index = key.Y * resourceMapModule.GetIndiceColumnCount() + key.X;
			var region = resourceMapModule.GetIndice(index);
			if (region == null || !harvDangerUntil.TryGetValue(key, out var stamp))
			{
				harvReturnTracked.Remove(key);
				harvReturnWire.Remove(key);
				harvReturnSight.Remove(key);
				return;
			}

			var actual = harvReturnOrders.StampEnds(index);
			var stillStamped = now < stamp.Until;
			var sight = harvReturnSight.GetValueOrDefault(key);
			if (!stillStamped && now >= sight.Next)
			{
				sight = (now + HarvReturnSightInterval, HarvReturnSeenWeapon(index, region.IndiceCenter));
				harvReturnSight[key] = sight;
			}

			var needsClosure = stillStamped || sight.Seen;
			var pending = harvReturnWire.GetValueOrDefault(key) > now;

			if (!needsClosure && actual <= now && !pending)
			{
				harvDangerUntil.Remove(key);
				harvReturnWire.Remove(key);
				harvReturnSight.Remove(key);
				harvReturnTracked.Remove(key);
				return;
			}

			harvReturnStamps.Enqueue(key);
			if (pending || needsClosure && actual > now + HarvReturnRetryTicks
				|| !needsClosure && actual <= now)
				return;

			var end = !needsClosure ? 0 : stillStamped ? stamp.Until : now + HarvVisibleClosureTicks;
			// A renewal near the unextended stamp's own end would be a duplicate.
			if (end == actual)
				return;

			harvReturnWire[key] = now + HarvReturnWireGrace;
			bot.QueueOrder(HarvRegionOrders.ClosureOrder(player.PlayerActor, index, end));
		}

		bool HarvReturnSeenWeapon(int region, CPos center)
		{
			foreach (var enemy in world.FindActorsInCircle(world.Map.CenterOfCell(center), WDist.FromCells(2 * resourceMapModule.GetIndiceSideLength())))
			{
				if (!enemy.IsInWorld || enemy.IsDead || enemy.OccupiesSpace == null || harvReturnOrders.RegionAt(enemy.Location) != region
					|| !enemy.CanBeViewedByPlayer(player))
					continue;

				foreach (var attack in enemy.TraitsImplementing<AttackBase>())
				{
					if (attack.IsTraitDisabled)
						continue;

					foreach (var gun in attack.Armaments)
					{
						if (gun.IsTraitDisabled || !gun.Weapon.Warheads.Any(w => w is DamageWarhead damage && damage.Damage > 0))
							continue;

						foreach (var truck in harvesters.Keys)
							if (truck.IsInWorld && !truck.IsDead && enemy.AppearsHostileTo(truck)
								&& gun.Weapon.IsValidAgainst(Target.FromActor(truck), world, enemy))
								return true;
					}
				}
			}

			return false;
		}

		void HarvReturnChoosePilot(IBot bot, HarvesterTraitWrapper harv, int now)
		{
			var actor = harv.Actor;
			var wait = harvReturnWait[actor];
			harvReturnWait[actor] = wait with { ProbeAfter = now + HarvPilotProbeRetryTicks };
			var locomotor = harv.Mobile.Locomotor;
			var dock = harv.DockClientManager.LastReservedHost;
			var source = dock == null ? actor.Location : world.Map.CellContaining(dock.DockPosition);
			var pathfinder = harv.Mobile.PathFinder;
			var dangerWindow = HarvDangerTicks();
			var best = long.MaxValue;
			var bestRegion = int.MaxValue;
			ResolveTeamMemory();
			threatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			harvReturnRegionScores.Clear();
			harvReturnBestCells.Clear();
			var known = KnownOre();
			var candidates = known != null ? HarvestCells(known) : resourceTypesByCell.Where(pair => CellOreKnown(pair.Key));
			foreach (var (cell, type) in candidates)
			{
				var region = harvReturnOrders.RegionAt(cell);
				if (region < 0 || harvReturnOrders.FallingEnds(region) > now || !harv.Harvester.Info.Resources.Contains(type)
					|| !claimLayer.CanClaimCell(actor, cell) || harvReturnFailed.GetValueOrDefault(new(source, locomotor, region)) > now
					|| !pathfinder.PathMightExistForLocomotorBlockedByImmovable(locomotor, actor.Location, cell))
					continue;

				if (!harvReturnRegionScores.TryGetValue(region, out var score))
				{
					var field = resourceMapModule.GetIndice(region);
					var closed = harvReturnOrders.ClosureEnds(region) > now;
					score = closed
						? 1L + Math.Max(0, threatProviders.MergedThreatAt(field.IndiceCenter, dangerWindow) + DecayedLossAt(field.IndiceIndex, now, dangerWindow))
						: 0;
					harvReturnRegionScores.Add(region, score);
				}

				if (score < best || score == best && region < bestRegion)
				{
					best = score;
					bestRegion = region;
					harvReturnBestCells.Clear();
				}

				if (region == bestRegion)
					harvReturnBestCells.Add(cell);
			}

			if (harvReturnBestCells.Count == 0)
				return;

			var key = new HarvReturnFailed(source, locomotor, bestRegion);
			var path = pathfinder.FindPathToTargetCells(actor, actor.Location, harvReturnBestCells, BlockedByActor.Stationary);
			if (path.Count == 0)
			{
				harvReturnFailed[key] = now + HarvReturnRetryTicks;
				return;
			}

			if (!HarvestOrderMayIssue(actor))
				return;

			var destination = path[0];
			if (best > 0)
			{
				bot.QueueOrder(HarvRegionOrders.TripOrder(player.PlayerActor, actor, bestRegion, now + HarvRegionOrders.MaxTripTicks));
				harvReturnPending = new HarvReturnPending(actor, key, actor.Location, now + HarvReturnWireGrace);
			}

			bot.QueueOrder(new Order("Harvest", actor, Target.FromCell(world, destination), false));
			if (best == 0)
				harvReturnWait.Remove(actor);

			HarvReturnDestination(actor, destination, best > 0 ? "fallback" : "return_safe");
		}
	}
}
