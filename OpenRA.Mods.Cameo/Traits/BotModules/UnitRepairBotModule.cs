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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CN2 (AI_MASTER_PLAN §3, crystallized-nexus 30cf70a): port of CNRepairManagerBotModule. Sends damaged idle
	// base units to allied repair facilities - a depot (Repairable), a repair-near building (RepairableNear), or
	// within aura range of a mobile repairer (MobileRepairActorTypes). Building repair is owned by
	// BaseRepairBotModule (§19.3); this module only ever orders units.
	//
	// Cameo changes vs the donor:
	//  - Unit ownership is the §19.6 lease contract, not the CN squad manager: a unit ordered to a facility is
	//    claimed for the trip (BotLeasePurpose.Repair) so nothing re-drafts it mid-walk; claims renew every scan
	//    and release when the unit is healed, dead or gone. Without a registry (classic) nothing is claimed and
	//    every unit behaves as the donor's did.
	//  - The RepairableInBarracks path is dropped: that trait is CN-only and no Cameo pack declares it. If a pack
	//    wants barracks healing, vendor the trait and restore the path.
	//  - Candidates iterate in ActorID order (the donor's HashSet order is not a contract).
	//  - CNBotPerf instrumentation dropped.
	[TraitLocation(SystemActors.Player)]
	[Desc("Sends damaged idle base units to allied repair facilities.")]
	public class UnitRepairBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Delay in ticks between repair scans.")]
		public readonly int RepairScanInterval = 75;

		[Desc("Minimum damage state required before a unit is sent to repair.")]
		public readonly DamageState MinimumDamageState = DamageState.Light;

		[Desc("Maximum number of repair orders to issue on each scan.")]
		public readonly int MaxAssignmentsPerScan = 3;

		[Desc("Mobile repair actor types that should repair damaged idle units inside the base area.")]
		public readonly FrozenSet<string> MobileRepairActorTypes = FrozenSet<string>.Empty;

		[Desc("Only use mobile repairers when the damaged unit is within this many cells of one.")]
		public readonly int MobileRepairSearchRadius = 10;

		[Desc("UNIT-REPAIR-01 (switch, default off): the unit's Repair lease is claimed BEFORE each repair order (RepairNear, Repair, the mobile-repairer Move).",
			"A refused claim issues no order (a DEV line says so). Off = the order first and the claim after, as before. Armed for generic bots in ai.yaml.")]
		public readonly bool ClaimBeforeOrder = false;

		public override object Create(ActorInitializer init) { return new UnitRepairBotModule(init.Self, this); }
	}

	public class UnitRepairBotModule : ConditionalTrait<UnitRepairBotModuleInfo>, IBotTick, IBotNotifyIdleBaseUnits, IBotDecisionSource
	{
		const string LeaseOwner = nameof(UnitRepairBotModule);

		readonly List<UnitWposWrapper> idleBaseUnits = [];
		readonly HashSet<Actor> heldUnits = [];
		BotPeriod repairScanTicks; // STAGGER-06 F1
		readonly World world;
		readonly OpenRA.Player player;
		readonly CameoLogHub decisionHub; // BOT-DECISION-LOG-01: observation only; null sink in release.

		public UnitRepairBotModule(Actor self, UnitRepairBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			repairScanTicks = BotPeriod.F1(world.WorldTick, BotRng.For(self.Owner, nameof(UnitRepairBotModule)).Next(RepairScanInterval), RepairScanInterval);
			decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			decisionHub?.RegisterDecisionSource(this, player);
		}

		void IBotNotifyIdleBaseUnits.UpdatedIdleBaseUnits(List<UnitWposWrapper> idleUnits)
		{
			idleBaseUnits.Clear();
			idleBaseUnits.AddRange(idleUnits);
		}

		// REPAIR-USE-01: the repair queue takes units only while this module is enabled, because this module services it.
		protected override void TraitEnabled(Actor self) => RepairDispatch.Register(player);

		protected override void TraitDisabled(Actor self)
		{
			var leases = BotUnitLeases.Of(self.Owner);
			foreach (var a in heldUnits)
				BotMissionLease.EndExact(leases, a, LeaseOwner, BotLeasePurpose.Repair);

			heldUnits.Clear();
			idleBaseUnits.Clear();
			RepairDispatch.Unregister(self.Owner, leases);
		}

		public string ModuleId => "unit_repair";

		// Every record carries the seat: the player's index in world.Players, the index the header seat record writes.
		int Seat => Array.IndexOf(world.Players, player);

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			WriteSwitch(sink, tick, "RepairScanInterval", Info.RepairScanInterval.ToString(CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "MinimumDamageState", Info.MinimumDamageState.ToString());
			WriteSwitch(sink, tick, "MaxAssignmentsPerScan", Info.MaxAssignmentsPerScan.ToString(CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "MobileRepairSearchRadius", Info.MobileRepairSearchRadius.ToString(CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "MobileRepairActorTypes", Info.MobileRepairActorTypes.Count.ToString(CultureInfo.InvariantCulture));
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId)
				.Int("seat", Seat)
				.Int("held_units", heldUnits.Count)
				.Int("idle_base_units", idleBaseUnits.Count));
		}

		void IBotTick.BotTick(IBot bot)
		{
			// REPAIR-USE-01: the queue is serviced every tick, ahead of the scan gate.
			RepairDispatch.Service(bot, world, player);

			if (!repairScanTicks.TryFire(BotVisitClock.Of(bot)))
				return;
			var leases = BotUnitLeases.Of(bot.Player);

			// Reconcile held units first: release the healed and the gone, renew the rest so the lease
			// (not the unit's idle flag) is what keeps squads away while the trip is in progress.
			var prune = new List<Actor>();
			var busy = new List<Actor>();
			foreach (var a in heldUnits)
			{
				// A held unit can be destroyed between scans; TraitOrDefault on it throws, so the
				// alive/in-world check must come before any trait access.
				if (a.IsDead || !a.IsInWorld || a.Owner != bot.Player)
				{
					prune.Add(a);
					continue;
				}

				// REPAIR-USE-01: the queue has the unit now, or it was hit on its way and released. Its lease is not this list's any more.
				if (RepairDispatch.IsBusy(a))
				{
					busy.Add(a);
					continue;
				}

				var health = a.TraitOrDefault<IHealth>();
				if (health == null || health.DamageState < Info.MinimumDamageState || health.DamageState >= DamageState.Dead ||
					leases == null || !leases.TryClaim(a, LeaseOwner, BotLeasePurpose.Repair, LeaseHeartbeatTicks()))
					prune.Add(a);
			}

			foreach (var a in prune)
			{
				heldUnits.Remove(a);
				BotMissionLease.EndExact(leases, a, LeaseOwner, BotLeasePurpose.Repair);
			}

			heldUnits.ExceptWith(busy);

			var assignments = 0;
			var repairCandidates = new HashSet<Actor>(idleBaseUnits.Select(u => u.Actor).Where(a => a != null));
			foreach (var actor in world.ActorsHavingTrait<Repairable>())
				if (actor.Owner == bot.Player && !actor.IsDead && actor.IsInWorld && actor.IsIdle)
					repairCandidates.Add(actor);

			foreach (var actor in repairCandidates.OrderBy(a => a.ActorID))
			{
				if (assignments >= Info.MaxAssignmentsPerScan)
					break;

				if (actor.Owner != bot.Player || actor.IsDead || !actor.IsInWorld || !actor.IsIdle)
					continue;

				if (BotUnitLeases.IsClaimedByOther(leases, actor, LeaseOwner))
					continue;

				// REPAIR-USE-01: a queued waiter stands idle too. It must not be sent to a mobile repairer, and a unit that was just hit stays away for a while.
				if (RepairDispatch.IsBusy(actor))
					continue;

				// M2-d (switch McvSingleIssuer): only the MCV expansion manager orders an MCV, so repair never picks one. Off = no check.
				if (leases?.McvSingleIssuerOn == true && leases.IsMcvType(actor.Info))
					continue;

				var health = actor.TraitOrDefault<IHealth>();
				if (health == null || health.DamageState < Info.MinimumDamageState || health.DamageState >= DamageState.Dead)
					continue;

				var mobileRepair = TryAssignMobileRepair(bot, actor, leases);
				if (mobileRepair == MobileRepairResult.Ordered)
				{
					assignments++;
					Claim(bot, leases, actor);
					continue;
				}

				// Already standing at its repairer and being healed: nothing to order, and nothing to send
				// it away for either. Falling through here is what had a unit drive off to a service depot
				// while the aura beside it was already repairing it - and it does not spend an assignment
				// slot, since no order was issued.
				if (mobileRepair == MobileRepairResult.AlreadyServiced)
					continue;

				// UNIT-REPAIR-01: a refused claim issued no order, so the unit is not offered another one this scan.
				if (mobileRepair == MobileRepairResult.ClaimRefused)
					continue;

				// REPAIR-USE-01: depot and repair-near units join the queue (RepairDispatch), which claims the lease and then orders the unit.
				// An offer is not an assignment: the queue has no cap on units, and its own per-tick budget spreads the work.
				if (leases != null && (actor.Info.HasTraitInfo<RepairableNearInfo>() || actor.Info.HasTraitInfo<RepairableInfo>()))
					RepairDispatch.Offer(actor);
			}
		}

		bool ClaimBeforeOrderOn => Info.ClaimBeforeOrder;

		// UNIT-REPAIR-01: with the switch on, the claim is made here before the order, and a refused claim issues no order.
		bool ClaimFirst(IBot bot, IBotUnitLeases leases, Actor actor)
		{
			// No registry (classic): there is no claim to make, so the order goes out as before.
			if (leases == null)
				return true;

			if (leases.TryClaim(actor, LeaseOwner, BotLeasePurpose.Repair, LeaseHeartbeatTicks()))
			{
				heldUnits.Add(actor);
				return true;
			}

#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({bot.Player.ClientIndex}): UNIT-REPAIR refused the repair lease for {actor.Info.Name} {actor.ActorID}, no order (tick {actor.World.WorldTick})");
#endif
			return false;
		}

		void Claim(IBot bot, IBotUnitLeases leases, Actor actor)
		{
			// Switch on: the claim was already made before the order (ClaimFirst).
			if (ClaimBeforeOrderOn)
				return;

			if (leases != null && leases.TryClaim(actor, LeaseOwner, BotLeasePurpose.Repair, LeaseHeartbeatTicks()))
				heldUnits.Add(actor);
		}

		/// <summary>
		/// What became of a mobile-repair attempt. Three outcomes, because two of them used to share the
		/// same "false" and the caller could not tell them apart: a unit already parked at its repairer,
		/// being healed by its aura, was read as "mobile repair not possible" and sent off to a distant
		/// service depot on the very next scan.
		/// </summary>
		enum MobileRepairResult { NotApplicable, AlreadyServiced, Ordered, ClaimRefused }

		MobileRepairResult TryAssignMobileRepair(IBot bot, Actor actor, IBotUnitLeases leases)
		{
			if (Info.MobileRepairActorTypes.Count == 0 || actor.Info.TraitInfoOrDefault<AircraftInfo>() != null)
				return MobileRepairResult.NotApplicable;

			var bestRepairer = idleBaseUnits
				.Where(u => u.Actor != null)
				.Select(u => u.Actor)
				.Where(a =>
					a != actor &&
					a.Owner == actor.Owner &&
					!a.IsDead &&
					a.IsInWorld &&
					a.IsIdle &&
					Info.MobileRepairActorTypes.Contains(a.Info.Name))

				// Ranked in world space, not in cells. CPos distance on a RectangularIsometric map is not
				// the distance on the ground: the same raw cell delta is a different real separation along
				// one axis than along the other, so the nearest repairer by this measure was not always the
				// nearest one, and the radius below let one damaged unit in and kept an equally close one
				// out depending on which way it happened to lie.
				.OrderBy(a => (a.CenterPosition - actor.CenterPosition).HorizontalLengthSquared)
				.FirstOrDefault();

			if (bestRepairer == null)
				return MobileRepairResult.NotApplicable;

			var maxRange = WDist.FromCells(Info.MobileRepairSearchRadius);
			var distanceSq = (bestRepairer.CenterPosition - actor.CenterPosition).HorizontalLengthSquared;
			if (distanceSq > (long)maxRange.Length * maxRange.Length)
				return MobileRepairResult.NotApplicable;

			// Already standing at the repairer: the unit is being serviced (or the repairer can't help
			// it), so there is nothing to order. Returning true here would burn one of the scan's
			// MaxAssignmentsPerScan slots on a no-op every single scan, starving units that do need
			// a repair order.
			// In cells, like the radius above. This read "<= 2" while distanceSq was a raw cell delta -
			// about one and a half cells - and measuring in world units now makes 2 a couple of pixels,
			// which no unit is ever inside. The check would have been dead.
			var atRepairer = WDist.FromCells(2);
			if (distanceSq <= (long)atRepairer.Length * atRepairer.Length)
				return MobileRepairResult.AlreadyServiced;

			if (ClaimBeforeOrderOn && !ClaimFirst(bot, leases, actor))
				return MobileRepairResult.ClaimRefused;

			bot.QueueOrder(new Order("Move", actor, Target.FromCell(actor.World, bestRepairer.Location), false));
			RecordRepairOrder("repair_order", "mobile_repairer_move", actor, bestRepairer);
			return MobileRepairResult.Ordered;
		}

		// BOT-DECISION-LOG-01: one record per repair order sent (repair near, depot, or a move to a mobile repairer).
		// Observation only; no-op when the sink is off. The already-serviced no-op is not recorded: it repeats every scan.
		void RecordRepairOrder(string decision, string reason, Actor unit, Actor target)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", decision)
				.Str("reason", reason)
				.Long("unit_id", unit.ActorID)
				.Str("unit", unit.Info.Name)
				.Long("target_id", target == null ? 0L : (long)target.ActorID));
		}

		void WriteSwitch(IBotDecisionSink sink, int tick, string name, string value)
		{
			sink.Commit(BotDecisionLine.Begin("switch", tick, "unit_repair")
				.Int("seat", Seat)
				.Str("name", name)
				.Str("value", value));
		}

		int RepairScanInterval => Info.RepairScanInterval > 0 ? Info.RepairScanInterval : 1;
		int LeaseHeartbeatTicks() => Math.Max(200, RepairScanInterval * 4);
	}
}
