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
	// SafeRouteCallsPerTick and pass budget. A deferral preserves an existing mission.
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

	public enum SpyRouteOutcome { Ready, Deferred, Refused }

	public sealed class SpyRetryMemo
	{
		readonly (uint Id, int Wait, long Due)[] slots = new (uint, int, long)[32];
		int next;

		public bool Waiting(uint id, int now)
		{
			foreach (var entry in slots)
				if (entry.Id == id && now < entry.Due)
					return true;

			return false;
		}

		public void Refuse(uint id, int now, int first, int cap, int lease)
		{
			var index = -1;
			for (var i = 0; i < slots.Length; i++)
				if (slots[i].Wait > 0 && slots[i].Id == id)
				{
					index = i;
					break;
				}

			if (index < 0)
			{
				index = next;
				next = (next + 1) % slots.Length;
				slots[index] = default;
			}

			var prior = slots[index];
			var wait = InfiltrationRules.Wait(now <= prior.Due + lease ? prior.Wait : 0, first, cap, lease);
			slots[index] = (id, wait, (long)now + wait);
		}
	}

	public static class InfiltrationRules
	{
		public static SpyRouteOutcome CheckRoute(IInfiltratorRoute routes, Actor mover, Locomotor locomotor,
			Actor objective, CPos home, out IReadOnlyList<CPos> path, out string reason)
		{
			if (routes.TryRoute(mover, locomotor, objective, out path, out reason) && path != null && path.Count > 0 &&
				routes.TrySafeExit(mover, locomotor, path[^1], home, out reason))
				return SpyRouteOutcome.Ready;

			path = null;
			return reason is "deferred:call_cap" or "deferred:expansion_budget" or "deferred:overrun_wait"
				? SpyRouteOutcome.Deferred : SpyRouteOutcome.Refused;
		}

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
			public EngineerBotModule Policy;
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
		int spyCursor;
		SpyRetryMemo spyRetries;

		// Bind Terra's single sight owner once. The old engine pin has no provider.
		static class SpySight
		{
			public static readonly Func<OpenRA.Player, Actor, bool> CanTarget =
				typeof(OpenRA.Mods.AS.Traits.ChangeOwnerOnGarrisonerInfo).Assembly
					.GetType("OpenRA.Mods.AS.Traits.BotOrderSight")?
					.GetMethod("CanTarget", new[] { typeof(OpenRA.Player), typeof(Actor) })?
					.CreateDelegate<Func<OpenRA.Player, Actor, bool>>();
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void SpyReceipt(uint target, string result)
		{
#if CAMEO_DEV_LOGGING
			Log.Write("debug", $"AI ({player.ClientIndex}): spy_mission tick={world.WorldTick} target={target} result={result}");
			if (decisionHub?.Decisions.Enabled == true)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "engineer")
					.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "spy_mission")
					.Long("target_id", target).Str("result", result));
#endif
		}

		bool MissionCoreOn(IBotUnitLeases leases) =>
			Info.SharedMissionCore && !coreLatch.Off(player, AblationIds.EngineerMissionCore) && PartingLeaseOn &&
			leases != null && leases.MissionCallers && leases.ExactReleases &&
			leases.IsMigratedLane(LeaseOwner) && BotMissionLease.PartingHelperOn(leases);

		bool BeginSharedMission(IBotUnitLeases leases, Actor mover, BotLeasePurpose purpose) =>
			BotMissionLease.Begin(leases, mover, LeaseOwner, purpose, Info.LeaseTicks);

		static bool VisibleEnemy(Actor actor, OpenRA.Player viewer) => CurrentlyEnemy(actor, viewer, SpySight.CanTarget);

		static bool CurrentlyEnemy(Actor actor, OpenRA.Player viewer, Func<OpenRA.Player, Actor, bool> sight)
		{
			if (actor == null || sight?.Invoke(viewer, actor) != true || actor.IsDead || !actor.IsInWorld)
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

			return ValidMissionOrder(order, job);
		}

		static bool ValidMissionOrder(Order order, SpyMission job)
		{
			var mover = job.Mover;
			if (mover == null || mover.IsDead || !mover.IsInWorld || mover.Owner != job.Owner || mover.World.WorldTick >= job.Deadline ||
				!InfiltrationRules.Held(BotUnitLeases.Of(mover.Owner)?.LeaseOf(mover),
				LeaseOwner, job.Token, job.Revision, mover.World.WorldTick))
				return false;

			return job.Policy?.spyMission == job && job.Policy.spyPayoff.Exclusive(mover) &&
				CanEnterSpy(mover, job.Objective, out _) && job.Objective.Location == job.Destination &&
				(!job.RequireDisguise || mover.EffectiveOwner?.Disguised == true) &&
				(order.OrderString != "Disguise" || CanDisguise(mover, job.Source));
		}

		void RefuseSpy(uint id)
		{
			(spyRetries ??= new()).Refuse(id, world.WorldTick, RouteRetryBaseTicksNow(), RouteRetryMaxTicksNow(), Info.LeaseTicks);
			SpyReceipt(id, "retry");
		}

		void VisitInfiltration(IBot bot)
		{
			var leases = BotUnitLeases.Of(player);
			if (spyMission != null || !MissionCoreOn(leases) || spyLatch.Off(player, AblationIds.Infiltrate) ||
				Info.LeaseTicks <= 1 || Info.PartingLeaseTicks <= 0 || !RouteBudgetOn || Info.SafeRouteCallsPerTick <= 0 || (object)this is not IInfiltratorRoute routes)
				return;

			spyIssuer = bot as OpenRA.Mods.Cameo.Traits.ModularBot;
			spyPayoff = this;
			var bids = spyPayoff?.CurrentBids;
			if (bids == null || bids.Count == 0)
				return;

			var best = 0;
			SpyBid pick = default;
			var count = Math.Min(bids.Count, RouteCallCap());
			if (count < bids.Count)
				SpyReceipt(0, "scan_capped");
			for (var i = 0; i < count; i++)
			{
				if (spyCursor >= bids.Count)
					spyCursor = 0;
				var bid = bids[spyCursor++];
				var a = bid.Mover;
				var t = bid.Objective;
				if (bid.Tick != world.WorldTick || a == null || t == null || IsGone(a) || !a.IsIdle ||
					a.Info.HasTraitInfo<CapturesInfo>() || a.Info.HasTraitInfo<RepairsBridgesInfo>() ||
					assigned.ContainsKey(a) || stuckUntil.ContainsKey(a) || leases.LeaseOf(a) != null || !spyPayoff.Exclusive(a) ||
					!CanEnterSpy(a, t, out var effects) || spyRetries?.Waiting(t.ActorID, world.WorldTick) == true ||
					!spyPayoff.TryValue(t, effects, out var value) ||
					!InfiltrationRules.Better(value, a.ActorID, t.ActorID, best, pick.Mover?.ActorID ?? 0, pick.Objective?.ActorID ?? 0))
					continue;

				best = value;
				pick = bid;
			}

			if (best <= 0 || pick.Mover.TraitOrDefault<Mobile>() is not Mobile mobile || !world.Map.Contains(initialBaseCenter))
				return;

			var result = InfiltrationRules.CheckRoute(routes, pick.Mover, mobile.Locomotor, pick.Objective,
				initialBaseCenter, out var path, out var reason);
			if (result != SpyRouteOutcome.Ready)
			{
				SpyReceipt(pick.Objective.ActorID, reason ?? "invalid_path");
				if (result == SpyRouteOutcome.Refused)
					RefuseSpy(pick.Objective.ActorID);
				return;
			}

			// A spy only starts on an unleased mover. Retain the acquisition token for rollback.
			if (leases.LeaseOf(pick.Mover) != null ||
				!leases.TryClaim(pick.Mover, LeaseOwner, BotLeasePurpose.Mission, Info.LeaseTicks, out var token))
				return;

			if (leases.LeaseOf(pick.Mover) is not BotLease live ||
				!InfiltrationRules.Held(live, LeaseOwner, token, live.Revision, world.WorldTick))
			{
				if (token > 0)
					leases.Release(pick.Mover, LeaseOwner, token);
				SpyReceipt(pick.Objective.ActorID, "claim_invalid");
				return;
			}

			spyMission = new SpyMission { Mover = pick.Mover, Objective = pick.Objective, Source = pick.DisguiseSource,
				Policy = this, Owner = player, Destination = pick.Objective.Location, Token = live.Token, Revision = live.Revision, Deadline = live.ExpiresTick };
			if (pick.Mover.EffectiveOwner?.Disguised != true && CanDisguise(pick.Mover, pick.DisguiseSource))
			{
				spyMission.AwaitDisguise = true;
				SpyIssue(bot, new Order("Disguise", pick.Mover, Target.FromActor(pick.DisguiseSource), false));
			}
			else
				ApproachSpy(bot, path);
		}

		static void QueueSpyOrder(Order order, SpyMission job, Action<Order> queue)
		{
			(spyOrders ??= new()).Add(order, job);
			queue(order);
		}

		void SpyIssue(IBot bot, Order order)
		{
			if (!ValidMissionOrder(order, spyMission))
				return;

			// Keep the original token, revision and expiry. Only the final Stop needs a parting lease.
			spyMission.QueuedTick = world.WorldTick;
			SpyReceipt(spyMission.Objective.ActorID, order.OrderString);
			QueueSpyOrder(order, spyMission, bot.QueueOrder);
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
				deferredExit = null;
				spyMission = null;
				return;
			}

			if (world.WorldTick + 1 < job.Deadline && MissionCoreOn(leases) && spyPayoff.Exclusive(mover) &&
				CanEnterSpy(mover, job.Objective, out _) && !InfiltrationRules.NeedsAbort(job.RequireDisguise,
					mover.EffectiveOwner?.Disguised == true, true, job.Objective.Location == job.Destination))
			{
				if (spyIssuer.HasOtherSpyWork(mover, true))
					return;
				if (!mover.IsIdle || job.QueuedTick == world.WorldTick || (job.Entering && world.WorldTick - job.QueuedTick < Info.PartingLeaseTicks))
					return;
				if (job.AwaitDisguise && mover.EffectiveOwner?.Disguised != true &&
					world.WorldTick - job.QueuedTick < Math.Max(1, Info.PartingLeaseTicks))
					return;

				job.AwaitDisguise = false;
				if (!job.Entering && (object)this is IInfiltratorRoute routes && mover.TraitOrDefault<Mobile>() is Mobile mobile)
				{
					var result = InfiltrationRules.CheckRoute(routes, mover, mobile.Locomotor, job.Objective,
						initialBaseCenter, out var path, out var reason);
					if (result == SpyRouteOutcome.Ready)
					{
						ApproachSpy(bot, path);
						return;
					}

					SpyReceipt(job.Objective.ActorID, reason ?? "invalid_path");
					if (result == SpyRouteOutcome.Deferred)
						return;
				}
			}

			// The strict dispatch gate refuses an order after release. Keep a short
			// parting lease for Stop. A completed idle handoff has no order left.
			if (!mover.IsIdle && spyPayoff.Exclusive(mover))
				PartOrder(bot, leases, mover, new Order("Stop", mover, false), BotLeasePurpose.Mission);
			else if (BotMissionLease.PartingHelperOn(leases))
				BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, mover, LeaseOwner, null, BotLeasePurpose.Mission);
			deferredExit = null;
			RefuseSpy(job.Objective.ActorID);
			spyMission = null;
		}
	}
}
