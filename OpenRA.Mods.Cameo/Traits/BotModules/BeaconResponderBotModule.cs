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
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using CAAIUtils = OpenRA.Mods.CA.AIUtils;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Phase 8: answers allied beacons. A beacon near remembered/visible enemies",
		"draws idle combat units through the risk gate; a beacon on an allied building",
		"draws a repair unit if the faction has one. Claims only from the squad",
		"manager's idle pool, never from squads. AI_FRANSBOT_RESEARCH.md phase 8.")]
	public class BeaconResponderBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Ticks between beacon scans.")]
		public readonly int ScanInterval = 25;

		[Desc("Maximum idle combat units sent to answer one hostile beacon.")]
		public readonly int MaxResponseUnits = 6;

		[Desc("Hostiles remembered/visible within this many cells of a beacon count as its target.")]
		public readonly int EnemySearchRadiusCells = 8;

		[Desc("An allied building within this many cells of a beacon triggers the support response.")]
		public readonly int SupportSearchRadiusCells = 4;

		[Desc("Minimum ticks a responder stays owned before an idle unit is released back to the pool.",
			"Covers the order-dispatch latency so a just-tasked unit is not reclaimed mid-handoff.")]
		public readonly int ReleaseAfterTicks = 50;

		[Desc("M2-e E3 (read only with the registry's MissionCallers on): how many scans a responder that is out of the world keeps its Beacon claim before it is let go. The same scan's release drops an",
			"out-of-world responder first, so this is the contract's bound, not a long hold.")]
		public readonly int ResponderDeferredBound = 3;

		public override object Create(ActorInitializer init) { return new BeaconResponderBotModule(init.Self, this); }
	}

	public class BeaconResponderBotModule : ConditionalTrait<BeaconResponderBotModuleInfo>,
		IBotTick, IBotEnabled, IBotNotifyIdleBaseUnits
	{
		readonly World world;
		readonly OpenRA.Player player;
		readonly Predicate<Actor> unitCannotBeOrdered;

		readonly List<UnitWposWrapper> responders = new();
		readonly Dictionary<Actor, BotCooldown> responderReleaseCooldowns = new();

		// M2-e E3: the token of each responder's Beacon claim (0 = none captured), and the deferred-beat counter of the K3 bound.
		readonly Dictionary<Actor, long> responderTokens = new();
		readonly Dictionary<Actor, int> responderDeferred = new();

		IBotRegionThreatProvider[] threatProviders;
		List<UnitWposWrapper> idlePool = new();
		BotPeriod scanTicks; // STAGGER-06 F1
		int lastProcessedTick = -1;

		public BeaconResponderBotModule(Actor self, BeaconResponderBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			unitCannotBeOrdered = a => a == null || a.IsDead || !a.IsInWorld || a.Owner != player;
		}

		protected override void TraitEnabled(Actor self)
		{
			threatProviders = self.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
			scanTicks = BotPeriod.F1(player.World.WorldTick, BotRng.For(player, nameof(BeaconResponderBotModule)).Next(0, Info.ScanInterval), Info.ScanInterval);
		}

		void IBotEnabled.BotEnabled(IBot bot) { }

		void IBotNotifyIdleBaseUnits.UpdatedIdleBaseUnits(List<UnitWposWrapper> unitsHangingAroundTheBase)
		{
			idlePool = unitsHangingAroundTheBase;
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (!scanTicks.TryFire(BotVisitClock.Of(bot)))
				return;

			var tracker = world.WorldActor.TraitOrDefault<BeaconTracker>();
			if (tracker == null)
				return;

			var tick = world.WorldTick;
			var maxSeen = lastProcessedTick;
			foreach (var entry in tracker.Entries)
			{
				if (entry.Tick <= lastProcessedTick)
					continue;

				maxSeen = System.Math.Max(maxSeen, entry.Tick);

				// Only allied beacons, and not our own.
				if (entry.Owner == player || !entry.Owner.IsAlliedWith(player))
					continue;

				Respond(bot, entry);
			}

			lastProcessedTick = maxSeen;

			// LC1 heartbeat: renew every responder each scan; one dropped by the release below stops being renewed.
			var leases = BotUnitLeases.Of(player);
			if (leases != null)
				HeartbeatResponders(leases);

			// Release responders that are done (same ownership-release discipline as scouts).
			if (responders.Count != 0)
			{
				var squadOwned = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>()
					.Where(m => !m.IsTraitDisabled)
					.SelectMany(m => m.Squads)
					.SelectMany(s => s.Units)
					.Select(u => u.Actor)
					.ToHashSet();

				foreach (var r in responders.Where(u =>
					unitCannotBeOrdered(u.Actor) || squadOwned.Contains(u.Actor) ||
					u.Actor.IsIdle && responderReleaseCooldowns.GetValueOrDefault(u.Actor).Ready(tick)).ToArray())
				{
					responderReleaseCooldowns.Remove(r.Actor);
					responders.Remove(r);

					// M2-e E3 (c): the Beacon claim ends exactly, by its captured token, BEFORE the unit enters the pool, so the pool's heartbeat adopts a free unit
					// instead of dropping it as 'held by another' until the claim expires.
					EndResponderClaim(leases, r.Actor);

					// Alive and not squad-owned -> hand back to the idle pool; a unit
					// removed from the pool but only held in activeUnits is stranded
					// (FindNewUnits skips activeUnits), so squads would never see it.
					if (!unitCannotBeOrdered(r.Actor) && !squadOwned.Contains(r.Actor)
						&& idlePool != null && idlePool.All(u => u.Actor != r.Actor))
						idlePool.Add(r);
				}
			}
		}

		void Respond(IBot bot, BeaconTracker.Entry entry)
		{
			var cell = world.Map.CellContaining(entry.Position);
			var threat = threatProviders.MergedThreatAt(cell);

			// Visible enemies near the beacon count too — gated by CanBeViewedByPlayer so
			// actors hidden under fog/shroud do not leak into the response decision.
			var visibleEnemies = world.FindActorsInCircle(entry.Position, WDist.FromCells(Info.EnemySearchRadiusCells))
				.Where(a => !a.IsDead && a.IsInWorld && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
					&& a.CanBeViewedByPlayer(player))
				.Where(a => !SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
				.ToList();

			if (threat > 0 || visibleEnemies.Count > 0)
			{
				CombatResponse(bot, cell, threat + visibleEnemies.Sum(a => a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0));
				return;
			}

			// Support response: allied building near the beacon pulls a repair unit.
			var alliedBuilding = world.FindActorsInCircle(entry.Position, WDist.FromCells(Info.SupportSearchRadiusCells))
				.FirstOrDefault(a => !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>() &&
					a.Owner.IsAlliedWith(player));

			if (alliedBuilding != null)
				SupportResponse(bot, cell);
		}

		const string LeaseOwner = nameof(BeaconResponderBotModule);

		// E3 (b): with MissionCallers on, a responder's heartbeat settles the lease it holds under its captured token (Settle): Qualified renews exactly that lease, Deferred keeps it, Invalid ends
		// it. A responder whose lease is no longer ours (another owner took it, e.g. an emergency) is dropped WITHOUT going back to the pool. Row off, or no token captured: the old TryClaim renewal.
		void HeartbeatResponders(IBotUnitLeases leases)
		{
			List<(UnitWposWrapper Unit, bool ToPool)> gone = null;
			foreach (var r in responders)
			{
				if (!leases.MissionCallers || !responderTokens.TryGetValue(r.Actor, out var token) || token == 0)
				{
					leases.TryClaim(r.Actor, LeaseOwner, BotLeasePurpose.Beacon, ResponderLeaseTicks);
					continue;
				}

				responderDeferred.TryGetValue(r.Actor, out var beats);
				var verdict = BotMissionLease.BoundDeferred(r.Actor.IsDead ? BotQualify.Invalid : !r.Actor.IsInWorld ? BotQualify.Deferred : BotQualify.Qualified,
					ref beats, System.Math.Max(0, Info.ResponderDeferredBound));
				if (beats == 0)
					responderDeferred.Remove(r.Actor);
				else
					responderDeferred[r.Actor] = beats;

				if (!BotMissionLease.Settle(leases, r.Actor, LeaseOwner, token, BotLeasePurpose.Beacon, ResponderLeaseTicks, verdict))
				{
					// K1 (review f8123156): a refused renewal has two causes. Another owner holds the unit, or it is dead: drop it, it is not ours to return. Nobody holds it and it is alive
					// (the claim simply expired: a slot gap, a restore): it goes back to the pool, or it would stay in the squad manager's activeUnits and nothing would take it again.
					(gone ??= new List<(UnitWposWrapper, bool)>()).Add((r, !r.Actor.IsDead && leases.LeaseOf(r.Actor) == null));
				}
			}

			if (gone == null)
				return;

			foreach (var (r, toPool) in gone)
			{
				responders.Remove(r);
				responderReleaseCooldowns.Remove(r.Actor);
				responderDeferred.Remove(r.Actor);
				if (!toPool)
				{
					responderTokens.Remove(r.Actor);
					continue;
				}

				// The same rule as the release loop: alive, and not already in the pool. A unit nobody holds cannot be squad-owned (a squad member holds a Squad lease).
				EndResponderClaim(leases, r.Actor);
				if (!unitCannotBeOrdered(r.Actor) && idlePool != null && idlePool.All(u => u.Actor != r.Actor))
					idlePool.Add(r);
			}
		}

		void EndResponderClaim(IBotUnitLeases leases, Actor actor)
		{
			responderTokens.TryGetValue(actor, out var token);
			responderTokens.Remove(actor);
			responderDeferred.Remove(actor);
			if (leases == null || !leases.ExactReleases)
				return;

			if (token != 0)
				leases.Release(actor, LeaseOwner, token);
			else
				BotMissionLease.EndExact(leases, actor, LeaseOwner, BotLeasePurpose.Beacon);
		}

		// LC1: three scans — survives the order latency, frees a dropped responder within seconds.
		int ResponderLeaseTicks => 3 * System.Math.Max(1, Info.ScanInterval);

		void CombatResponse(IBot bot, CPos cell, int threat)
		{
			if (idlePool == null)
				return;

			var leases = BotUnitLeases.Of(player);
			var candidates = idlePool
				.Where(u => !unitCannotBeOrdered(u.Actor) && u.Actor.Info.HasTraitInfo<ArmamentInfo>()
					&& responders.All(r => r.Actor != u.Actor)
					&& !BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner)
					&& !(leases?.McvSingleIssuerOn == true && leases.IsMcvType(u.Actor.Info))) // M2-d (switch McvSingleIssuer): never an MCV
				.OrderBy(u => (u.Actor.CenterPosition - world.Map.CenterOfCell(cell)).Length)
				.Take(Info.MaxResponseUnits)
				.ToList();

			if (candidates.Count == 0)
				return;

			var value = candidates.Sum(u => u.Actor.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
			var manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>()
				.FirstOrDefault(m => !m.IsTraitDisabled);
			var margin = manager?.Info.AttackRiskMargin ?? 25;

			// The risk gate applies: do not feed a beacon the enemy out-values us on.
			if (!SquadManagerBotModuleCA.PassesRiskGate(value, threat, margin))
				return;

			// M2-e E3 (a): claim first, per unit. A unit leaves the pool only after its Beacon claim succeeded (under the pool lease this is the Idle-yields transfer), and only claimed
			// units are ordered. No registry = every claim succeeds, as before.
			var claimed = new List<UnitWposWrapper>(candidates.Count);
			foreach (var u in candidates)
			{
				if (!BotUnitLeases.TryClaim(leases, u.Actor, LeaseOwner, BotLeasePurpose.Beacon, ResponderLeaseTicks, out var token))
					continue;

				idlePool.Remove(u);
				responders.Add(u);
				responderTokens[u.Actor] = token;
				StartResponderReleaseCooldown(u.Actor);
				claimed.Add(u);
			}

			if (claimed.Count == 0)
				return;

			bot.QueueOrder(new Order("AttackMove", null, Target.FromCell(world, cell), false,
				groupedActors: claimed.Select(u => u.Actor).ToArray()));
			CAAIUtils.BotDebug("AI ({0}): beacon response — {1} units to {2}", player.ClientIndex, claimed.Count, cell);
		}

		void SupportResponse(IBot bot, CPos cell)
		{
			if (idlePool == null)
				return;

			// WIRE-FIX-01 A4: the same lease discipline as the combat response above. A unit another module holds (an engineer on a job, a unit under repair)
			// is not a candidate, and the pick is claimed before it is ordered: the Move was refused at the order gate otherwise, with the unit already out of the pool.
			var leases = BotUnitLeases.Of(player);
			var support = idlePool
				.Where(u => !unitCannotBeOrdered(u.Actor) && responders.All(r => r.Actor != u.Actor)
					&& !BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner)
					&& (u.Actor.Info.HasTraitInfo<RepairsUnitsInfo>() || u.Actor.Info.HasTraitInfo<InstantlyRepairsInfo>()
						|| u.Actor.Info.HasTraitInfo<RepairsBridgesInfo>()))
				.OrderBy(u => (u.Actor.CenterPosition - world.Map.CenterOfCell(cell)).Length)
				.FirstOrDefault();

			if (support == null || !BotUnitLeases.TryClaim(leases, support.Actor, LeaseOwner, BotLeasePurpose.Beacon, ResponderLeaseTicks, out var supportToken))
				return;

			idlePool.Remove(support);
			responders.Add(support);
			responderTokens[support.Actor] = supportToken;
			StartResponderReleaseCooldown(support.Actor);
			bot.QueueOrder(new Order("Move", support.Actor, Target.FromCell(world, cell), false));
			CAAIUtils.BotDebug("AI ({0}): beacon support response — {1} to {2}", player.ClientIndex, support.Actor, cell);
		}

		void StartResponderReleaseCooldown(Actor actor)
		{
			var cooldown = new BotCooldown();
			cooldown.Start(world.WorldTick, Info.ReleaseAfterTicks);
			responderReleaseCooldowns[actor] = cooldown;
		}
	}
}
