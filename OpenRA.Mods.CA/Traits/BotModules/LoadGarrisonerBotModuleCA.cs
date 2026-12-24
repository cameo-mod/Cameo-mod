#region Copyright & License Information
/*
 * Copyright 2007-2022 The OpenRA Developers (see AUTHORS)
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
using OpenRA.Activities;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Manages AI load unit related with " + nameof(Garrisonable) + " and " + nameof(Garrisoner) + " traits.")]
	public class LoadGarrisonerBotModuleCAInfo : ConditionalTraitInfo
	{
		[Desc("Actor types that can be targeted for load, must have " + nameof(Garrisonable) + ".",
			"Leave this empty to include all actors.")]
		public readonly HashSet<string> GarrisonableUnit = null;

		[Desc("Actor types that used for loading, must have " + nameof(Passenger) + ".",
			"Leave this empty to include all actors.")]
		public readonly HashSet<string> GarrisonerUnit = null;

		[Desc("Scan suitable actors and target in this interval.")]
		public readonly int ScanTick = 457;

		[Desc("Don't load Garrisoner to this actor if damage state is worse than this.")]
		public readonly DamageState ValidDamageState = DamageState.Heavy;

		[Desc("Load passengers max to this amount per scan.")]
		public readonly int PassengersPerScan = 2;

		public override object Create(ActorInitializer init) { return new LoadGarrisonerBotModuleCA(init.Self, this); }
	}

	public class LoadGarrisonerBotModuleCA : ConditionalTrait<LoadGarrisonerBotModuleCAInfo>, IBotTick, ITransportOrderRefusal
	{
		void ITransportOrderRefusal.TransportOrderRefused(Actor unit)
		{
			for (var i = activeGarrisoner.Count - 1; i >= 0; i--)
				if (activeGarrisoner[i].Actor == unit)
					activeGarrisoner.RemoveAt(i);
		}

		// AR-9 (§19.6): the loader holds a BotLeasePurpose.Garrison claim on every walking
		// garrisoner — an idle infantry unit is squad-draftable, so without the claim a squad
		// could draft a unit already marching to a garrison. Renewed each scan, released when
		// the unit boards, goes stuck or is lost, and all released on TraitDisabled. Under
		// classicbot the registry is absent and every helper is a no-op — bit-identical.
		const string LeaseOwner = nameof(LoadGarrisonerBotModuleCA);

		readonly World world;
		readonly Player player;
		readonly Predicate<Actor> unitCannotBeOrdered;
		readonly Predicate<Actor> unitCannotBeOrderedOrIsBusy;
		readonly Predicate<Actor> unitCannotBeOrderedOrIsIdle;
		readonly Predicate<Actor> invalidTransport;

		readonly List<UnitWposWrapper> activeGarrisoner = new();

		// Stuck units are ignored only for a while — a unit blocked by traffic should
		// get another attempt instead of being blacklisted until it dies.
		readonly Dictionary<Actor, int> stuckGarrisoner = new();
		const int StuckExpiryTicks = 9144;

		// PERF-AUDIT (a): PathExist is a real path search. At most MaxPathChecksPerScan real calls per scan; a failed garrisoner
		// is skipped until PathRetryTicks later and does not spend the budget (same shape as LoadCargoBotModuleAS).
		const int MaxPathChecksPerScan = 6;
		const int PathRetryTicks = 150;
		readonly Dictionary<(Actor Passenger, Actor Transport), int> unreachableUntil = new();
		readonly List<(Actor Passenger, Actor Transport)> expiredUnreachable = [];
		BotPeriod minAssignRoleDelayTicks; // STAGGER-06 F1

		public LoadGarrisonerBotModuleCA(Actor self, LoadGarrisonerBotModuleCAInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			invalidTransport = a => a == null || a.IsDead || !a.IsInWorld || (a.Owner.RelationshipWith(player) != PlayerRelationship.Neutral && a.Owner != player);
			unitCannotBeOrdered = a => a == null || a.IsDead || !a.IsInWorld || a.Owner != player;
			unitCannotBeOrderedOrIsBusy = a => unitCannotBeOrdered(a) || !(a.IsIdle || a.CurrentActivity is FlyIdle);
			unitCannotBeOrderedOrIsIdle = a => unitCannotBeOrdered(a) || a.IsIdle || a.CurrentActivity is FlyIdle;
		}

		protected override void TraitEnabled(Actor self)
		{
			// Avoid all AIs reevaluating assignments on the same tick, randomize their initial evaluation delay.
			minAssignRoleDelayTicks = BotPeriod.F1(world.WorldTick, BotRng.For(player, nameof(LoadGarrisonerBotModuleCA)).Next(0, Info.ScanTick), Info.ScanTick);
		}

		protected override void TraitDisabled(Actor self)
		{
			var leases = BotUnitLeases.Of(player);
			foreach (var g in activeGarrisoner)
				BotMissionLease.EndExact(leases, g.Actor, LeaseOwner, BotLeasePurpose.Garrison);

			activeGarrisoner.Clear();
			stuckGarrisoner.Clear();
		}

		public static int LeaseHeartbeatTicks(int scanTick) => Math.Max(200, scanTick * 4);

		void IBotTick.BotTick(IBot bot)
		{
			if (minAssignRoleDelayTicks.TryFire(BotVisitClock.Of(bot)))
			{

				var leases = BotUnitLeases.Of(player);

				// Heartbeat: a garrisoner that is still ours renews its lease; one that boarded (idle
				// again), is gone or whose renewal lost the claim is released and dropped.
				activeGarrisoner.RemoveAll(u =>
				{
					var lost = unitCannotBeOrderedOrIsIdle(u.Actor)
						|| !BotUnitLeases.TryClaim(leases, u.Actor, LeaseOwner, BotLeasePurpose.Garrison, LeaseHeartbeatTicks(Info.ScanTick));
					if (lost)
						BotMissionLease.EndExact(leases, u.Actor, LeaseOwner, BotLeasePurpose.Garrison);

					return lost;
				});
				foreach (var a in stuckGarrisoner.Keys.Where(a => unitCannotBeOrdered(a) || stuckGarrisoner[a] <= world.WorldTick).ToList())
					stuckGarrisoner.Remove(a);
				for (var i = 0; i < activeGarrisoner.Count; i++)
				{
					var p = activeGarrisoner[i];
					if (p.Actor.CurrentActivity.ChildActivity != null
						&& p.Actor.CurrentActivity.ChildActivity.ActivityType == ActivityType.Move
						&& p.Actor.CenterPosition == p.WPos)
					{
						stuckGarrisoner[p.Actor] = world.WorldTick + StuckExpiryTicks;

						// Order before release (GC-1 convention): the Stop is ours while the lease is held.
						if (leases != null && leases.TransportPartingLeaseOn)
							BotMissionLease.OrderThenPart(bot.QueueOrder, leases, p.Actor, LeaseOwner, new Order("Stop", p.Actor, false), BotLeasePurpose.Garrison, 25);
						else if (BotMissionLease.PartingHelperOn(leases))
							BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, p.Actor, LeaseOwner, new Order("Stop", p.Actor, false), BotLeasePurpose.Garrison);
						else
						{
							bot.QueueOrder(new Order("Stop", p.Actor, false));
							BotMissionLease.EndExact(leases, p.Actor, LeaseOwner, BotLeasePurpose.Garrison);
						}
						activeGarrisoner.RemoveAt(i);
						i--;
					}

					p.WPos = p.Actor.CenterPosition;
				}

				var tcs = world.ActorsWithTrait<Garrisonable>().Where(
				at =>
				{
					var health = at.Actor.TraitOrDefault<IHealth>()?.DamageState;
					return (Info.GarrisonableUnit == null || Info.GarrisonableUnit.Contains(at.Actor.Info.Name)) && !invalidTransport(at.Actor)
					&& !BotBunkerRule.Managed(at.Actor) && at.Trait.HasSpace(1) && (health == null || health < Info.ValidDamageState);
				}).ToArray();

				if (tcs.Length == 0)
					return;

				var tc = tcs.Random(BotRng.For(player, nameof(LoadGarrisonerBotModuleCA)));
				var garrisonable = tc.Trait;
				var transport = tc.Actor;
				var spaceTaken = 0;

				var garrisoner = world.ActorsWithTrait<Garrisoner>().Where(at => !unitCannotBeOrderedOrIsBusy(at.Actor)
					&& (Info.GarrisonerUnit == null || Info.GarrisonerUnit.Contains(at.Actor.Info.Name))
					&& !stuckGarrisoner.ContainsKey(at.Actor)
					&& !BotBunkerRule.ReservedHero(at.Actor)
					&& !BotUnitLeases.IsClaimedByOther(leases, at.Actor, LeaseOwner)
					&& garrisonable.HasSpace(at.Trait.Info.Weight))
						.OrderBy(at => (at.Actor.CenterPosition - transport.CenterPosition).HorizontalLengthSquared);

				var orderedActors = new List<Actor>();

				var passengerCount = 0;

				// PERF-AUDIT (a): forget expired PathExist failures, so the map holds only live ones.
				if (unreachableUntil.Count > 0)
				{
					expiredUnreachable.Clear();
					foreach (var entry in unreachableUntil)
						if (world.WorldTick >= entry.Value)
							expiredUnreachable.Add(entry.Key);

					foreach (var expired in expiredUnreachable)
						unreachableUntil.Remove(expired);
				}

				var pathChecks = 0;
				foreach (var g in garrisoner)
				{
					if (unreachableUntil.TryGetValue((g.Actor, transport), out var retryTick) && world.WorldTick < retryTick)
						continue;

					if (pathChecks++ >= MaxPathChecksPerScan)
						break;

					if (!AIUtils.PathExist(g.Actor, transport.Location, transport))
					{
						unreachableUntil[(g.Actor, transport)] = world.WorldTick + PathRetryTicks;
						continue;
					}

					if (garrisonable.HasSpace(spaceTaken + g.Trait.Info.Weight))
					{
						// §19.6: claim before ordering — a garrisoner another module just took stays theirs.
						if (!BotUnitLeases.TryClaim(leases, g.Actor, LeaseOwner, BotLeasePurpose.Garrison, LeaseHeartbeatTicks(Info.ScanTick)))
							continue;

						spaceTaken += g.Trait.Info.Weight;
						orderedActors.Add(g.Actor);
						activeGarrisoner.Add(new UnitWposWrapper(g.Actor));
						passengerCount++;
					}

					if (!garrisonable.HasSpace(spaceTaken + 1) || passengerCount >= Info.PassengersPerScan)
						break;
				}

				if (orderedActors.Count > 0)
				{
					bot.QueueOrder(new Order("AttackMove", null, Target.FromCell(transport.World, transport.Location), false, groupedActors: orderedActors.ToArray()));
					bot.QueueOrder(new Order("EnterGarrison", null, Target.FromActor(transport), true, groupedActors: orderedActors.ToArray()));
				}
			}
		}
	}
}
