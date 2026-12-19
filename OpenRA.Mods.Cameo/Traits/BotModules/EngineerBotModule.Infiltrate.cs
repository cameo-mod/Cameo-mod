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
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// ENG-ROUTE-02 implements these on the Engineer partial. Each call consumes the existing
	// SafeRouteCallsPerTick and pass budget. Missing evidence, including a deferral, refuses.
	public interface IInfiltratorRoute
	{
		bool TryRoute(Actor mover, Locomotor locomotor, Actor visibleTarget, out IReadOnlyList<CPos> waypoints, out string refusal);
		bool TrySafeExit(Actor mover, Locomotor locomotor, CPos approach, CPos home, out string refusal);
	}

	public readonly record struct SpyBid(Actor Mover, Actor Objective, Actor DisguiseSource, int Tick);

	// Bounded observed bids only. No payoff owner yet. Unknown effects are never bids.
	public interface IInfiltrationPayoff
	{
		IReadOnlyList<SpyBid> CurrentBids { get; }
		bool TryValue(Actor visibleObjective, BitSet<TargetableType> matchingTypes, out int value);
		// Excludes squad/pool, repair, beacon, garrison, scout, crate, transport and HARASS
		// jobs, including queued jobs. Unknown issuer coverage fails closed.
		bool Exclusive(Actor mover);
	}

	public partial class EngineerBotModuleInfo
	{
		[Desc("Use the existing Engineer lane as the common mission owner for ground capture and infiltration.")]
		public readonly bool SharedMissionCore = false;

		[Desc("Enable infiltration only with reviewed payoff, ownership and locomotor route providers.")]
		public readonly bool SpyPolicy = false;
	}

	public static class InfiltrationRules
	{
		public static bool Better(int value, uint actor, uint target, int best, uint bestActor, uint bestTarget) =>
			value > 0 && (value > best || (value == best && (actor < bestActor || (actor == bestActor && target < bestTarget))));

		public static int Wait(int previous, int first, int cap, int lease) =>
			(int)Math.Clamp(previous <= 0 ? (long)first : 2L * previous, 1L, Math.Max(1L, Math.Min(cap, lease)));

		public static bool NeedsAbort(bool required, bool disguised, bool visible, bool sameCell) =>
			!visible || !sameCell || (required && !disguised);

		public static bool Held(BotLease? lease, string owner, long token, int revision, int now) =>
			token > 0 && lease is BotLease live && live.Owner == owner && live.Purpose == BotLeasePurpose.Mission &&
			live.Token == token && live.Revision == revision && now < live.ExpiresTick;
	}

	public partial class EngineerBotModule
	{
		sealed class SpyMission
		{
			public Actor Mover, Objective, Source;
			public OpenRA.Player Owner;
			public CPos Destination;
			public int QueuedTick;
			public long Token;
			public int Revision, Deadline;
			public bool AwaitDisguise, RequireDisguise, Entering;
		}

		static ConditionalWeakTable<Order, SpyMission> spyOrders;
		SpyMission spyMission;
		IInfiltrationPayoff spyPayoff;
		AblationLatch coreLatch, spyLatch;
		int spyRetryAt, spyWait;
		uint spyRefused;

		bool MissionCoreOn(IBotUnitLeases leases) =>
			Info.SharedMissionCore && !coreLatch.Off(player, AblationIds.EngineerMissionCore) && PartingLeaseOn &&
			leases != null && leases.MissionCallers && leases.ExactReleases &&
			leases.IsMigratedLane(LeaseOwner) && BotMissionLease.PartingHelperOn(leases);

		bool BeginSharedMission(IBotUnitLeases leases, Actor mover, BotLeasePurpose purpose) =>
			BotMissionLease.Begin(leases, mover, LeaseOwner, purpose, Info.LeaseTicks);

		static bool VisibleEnemy(Actor actor, OpenRA.Player viewer)
		{
			if (actor == null || !actor.CanBeViewedByPlayer(viewer) || actor.IsDead || !actor.IsInWorld)
				return false;

			var apparent = actor.EffectiveOwner?.Disguised == true ? actor.EffectiveOwner.Owner : actor.Owner;
			return apparent != null && viewer.RelationshipWith(apparent) == PlayerRelationship.Enemy;
		}

		static bool CanEnterSpy(Actor mover, Actor objective, out BitSet<TargetableType> effects)
		{
			effects = default;
			if (!VisibleEnemy(objective, mover.Owner))
				return false;

			var target = Target.FromActor(objective);
			foreach (var trait in mover.TraitsImplementing<Infiltrates>())
				if (!trait.IsTraitDisabled && trait.CanInfiltrateTarget(mover, target))
					effects = effects.Union(trait.Info.Types.Intersect(objective.GetEnabledTargetTypes()));

			return effects != default;
		}

		static bool CanDisguise(Actor mover, Actor source)
		{
			var disguise = mover.TraitOrDefault<Disguise>();
			return disguise != null && source != mover && VisibleEnemy(source, mover.Owner) &&
				disguise.Info.ValidRelationships.HasRelationship(mover.Owner.RelationshipWith(source.Owner)) &&
				disguise.Info.TargetTypes.Overlaps(source.GetEnabledTargetTypes());
		}

		// ModularBot rechecks the exact order immediately before dispatch. Ordinary Engineer
		// orders never enter this table. The registry independently checks the issuer stamp.
		internal static bool SpyOrderValid(Order order)
		{
			if (order == null || spyOrders == null || !spyOrders.TryGetValue(order, out var job))
				return true;

			var mover = job.Mover;
			if (mover.IsDead || !mover.IsInWorld || mover.Owner != job.Owner || mover.World.WorldTick >= job.Deadline ||
				!InfiltrationRules.Held(BotUnitLeases.Of(mover.Owner)?.LeaseOf(mover),
				LeaseOwner, job.Token, job.Revision, mover.World.WorldTick))
				return false;

			return CanEnterSpy(mover, job.Objective, out _) && job.Objective.Location == job.Destination &&
				(!job.RequireDisguise || mover.EffectiveOwner?.Disguised == true) &&
				(order.OrderString != "Disguise" || CanDisguise(mover, job.Source));
		}

		void RefuseSpy(uint id)
		{
			spyWait = InfiltrationRules.Wait(spyRefused == id ? spyWait : 0, RouteRetryBaseTicksNow(), RouteRetryMaxTicksNow(), Info.LeaseTicks);
			spyRefused = id;
			spyRetryAt = world.WorldTick + spyWait;
		}

		void VisitInfiltration(IBot bot)
		{
			var leases = BotUnitLeases.Of(player);
			if (spyMission != null || !MissionCoreOn(leases) || spyLatch.Off(player, AblationIds.Infiltrate) ||
				Info.LeaseTicks <= 1 || Info.PartingLeaseTicks <= 0 || !RouteBudgetOn || Info.SafeRouteCallsPerTick <= 0 || (object)this is not IInfiltratorRoute routes)
				return;

			spyPayoff ??= player.PlayerActor.TraitsImplementing<IInfiltrationPayoff>().FirstOrDefault();
			var bids = spyPayoff?.CurrentBids;
			if (bids == null || bids.Count > RouteCallCap())
				return;

			var best = 0;
			SpyBid pick = default;
			for (var i = 0; i < bids.Count; i++)
			{
				var bid = bids[i];
				var a = bid.Mover;
				var t = bid.Objective;
				if (bid.Tick != world.WorldTick || a == null || t == null || IsGone(a) || !a.IsIdle ||
					a.Info.HasTraitInfo<CapturesInfo>() || a.Info.HasTraitInfo<RepairsBridgesInfo>() ||
					assigned.ContainsKey(a) || stuckUntil.ContainsKey(a) || leases.LeaseOf(a) != null || !spyPayoff.Exclusive(a) ||
					!CanEnterSpy(a, t, out var effects) || (t.ActorID == spyRefused && world.WorldTick < spyRetryAt) ||
					!spyPayoff.TryValue(t, effects, out var value) ||
					!InfiltrationRules.Better(value, a.ActorID, t.ActorID, best, pick.Mover?.ActorID ?? 0, pick.Objective?.ActorID ?? 0))
					continue;

				best = value;
				pick = bid;
			}

			if (best <= 0 || pick.Mover.TraitOrDefault<Mobile>() is not Mobile mobile || !world.Map.Contains(initialBaseCenter))
				return;

			if (!routes.TryRoute(pick.Mover, mobile.Locomotor, pick.Objective, out var path, out _) ||
				path == null || path.Count == 0 || !routes.TrySafeExit(pick.Mover, mobile.Locomotor, path[^1], initialBaseCenter, out _))
			{
				RefuseSpy(pick.Objective.ActorID);
				return;
			}

			if (!BeginSharedMission(leases, pick.Mover, BotLeasePurpose.Mission) || leases.LeaseOf(pick.Mover) is not BotLease live ||
				!InfiltrationRules.Held(live, LeaseOwner, live.Token, live.Revision, world.WorldTick))
				return;

			spyMission = new SpyMission { Mover = pick.Mover, Objective = pick.Objective, Source = pick.DisguiseSource,
				Owner = player, Destination = pick.Objective.Location, Token = live.Token, Revision = live.Revision, Deadline = live.ExpiresTick };
			if (pick.Mover.EffectiveOwner?.Disguised != true && CanDisguise(pick.Mover, pick.DisguiseSource))
			{
				spyMission.AwaitDisguise = true;
				SpyIssue(bot, new Order("Disguise", pick.Mover, Target.FromActor(pick.DisguiseSource), false));
			}
			else
				ApproachSpy(bot, path);
		}

		void SpyIssue(IBot bot, Order order)
		{
			(spyOrders ??= new()).Add(order, spyMission);
			if (!SpyOrderValid(order))
				return;

			// A continuing order must retain its token until dispatch. Engineer PartOrder
			// refreshes the strict lane. Deadline remains fixed at original acquisition.
			spyMission.QueuedTick = world.WorldTick;
			var leases = BotUnitLeases.Of(player);
			PartOrder(bot, leases, spyMission.Mover, order, BotLeasePurpose.Mission);
			leases.TryRenewExpected(spyMission.Mover, LeaseOwner, spyMission.Token, BotLeasePurpose.Mission,
				spyMission.Deadline - world.WorldTick);
		}

		void ApproachSpy(IBot bot, IReadOnlyList<CPos> path)
		{
			var job = spyMission;
			job.RequireDisguise = job.Mover.EffectiveOwner?.Disguised == true;
			var approach = path[^1];
			if (job.Mover.Location != approach)
			{
				var next = path[0] == job.Mover.Location && path.Count > 1 ? path[1] : path[0];
				SpyIssue(bot, new Order("Move", job.Mover, Target.FromCell(world, next), false));
				return;
			}

			job.Entering = true;
			SpyIssue(bot, new Order("Infiltrate", job.Mover, Target.FromActor(job.Objective), false));
		}

		void MaintainInfiltration(IBot bot)
		{
			var job = spyMission;
			var leases = BotUnitLeases.Of(player);
			var mover = job.Mover;
			if (IsGone(mover) || !InfiltrationRules.Held(leases?.LeaseOf(mover), LeaseOwner, job.Token, job.Revision, world.WorldTick))
			{
				spyMission = null;
				return;
			}

			if (world.WorldTick + 1 < job.Deadline && MissionCoreOn(leases) && spyPayoff.Exclusive(mover) &&
				CanEnterSpy(mover, job.Objective, out _) && !InfiltrationRules.NeedsAbort(job.RequireDisguise,
					mover.EffectiveOwner?.Disguised == true, true, job.Objective.Location == job.Destination))
			{
				if (!mover.IsIdle || job.QueuedTick == world.WorldTick || (job.Entering && world.WorldTick - job.QueuedTick < Info.PartingLeaseTicks))
					return;
				if (job.AwaitDisguise && mover.EffectiveOwner?.Disguised != true &&
					world.WorldTick - job.QueuedTick < Math.Max(1, Info.PartingLeaseTicks))
					return;

				job.AwaitDisguise = false;
				if (!job.Entering && (object)this is IInfiltratorRoute routes && mover.TraitOrDefault<Mobile>() is Mobile mobile &&
					routes.TryRoute(mover, mobile.Locomotor, job.Objective, out var path, out _) && path != null && path.Count > 0 &&
					routes.TrySafeExit(mover, mobile.Locomotor, path[^1], initialBaseCenter, out _))
				{
					ApproachSpy(bot, path);
					return;
				}
			}

			// The strict dispatch gate refuses an order after release. Keep a short
			// parting lease for Stop. A completed idle handoff has no order left.
			if (!mover.IsIdle)
				PartOrder(bot, leases, mover, new Order("Stop", mover, false), BotLeasePurpose.Mission);
			else if (BotMissionLease.PartingHelperOn(leases))
				BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, mover, LeaseOwner, null, BotLeasePurpose.Mission);
			RefuseSpy(job.Objective.ActorID);
			spyMission = null;
		}
	}
}
