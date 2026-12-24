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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	// REPAIR-USE-01 (B_04). The one repair dispatcher of a bot.
	//
	// Ways in: UnitRepairBotModule offers idle damaged units (Offer). A squad gives a damaged member up through TryDispatch: the
	// squad pass, a retreat and a fire response. TryDispatch is all or nothing: false = nothing changed, so the caller's normal
	// order stands. The squad share (repair.squad_away_percent) is checked there, once, for every squad route.
	//
	// The queue for the pad is not here: RepairPadService keeps one queue per depot for all players (REPAIR-QUEUE-HUMAN-01). A unit that
	// joins gets one Repair order; the service then says when it waits, where, and when it enters. This class only reads that and
	// decides whether the unit stays. It gives a queued unit no Move. What it keeps itself are the depots without a pad queue:
	// RepairableNear buildings, aircraft, hospitals, and depots whose owner uses none.
	//
	// Per tick: engine work is paid from three fixed budgets. WorkPerTick: one unit joined, routed again, released or ordered.
	// LooksPerTick: one queued unit looked at. CellChecksPerTick: one map cell tested. What a budget does not reach stays queued
	// for the next tick; running out never means "no depot". One ledger is decided per tick; that step only reads values already
	// stored in memory. A lost depot hands its list over as one batch (RepairBacklog).
	//
	// Under fire: a hit ends the stay in the queue. The unit moves on to the depot area or home and is never stopped (MoveAway).
	// The lease is held until that order is queued, so SQUAD-FIRE takes over after it and has the last word.
	//
	// This file is not under Squads/: the files there may not queue bot orders directly (BotIdlePoolLeaseTest_M2eOrderDoor01).
	public static class RepairDispatch
	{
		public const string LeaseOwner = "UnitRepairBotModule";

		// Fixed safety budgets and timers.
		public const int WorkPerTick = 24;
		public const int LooksPerTick = 32;
		public const int CellChecksPerTick = 256;
		public const int RoundEveryTicks = 10;
		public const int MaxSquadSendsPerPass = 4;
		public const int LeaseHeartbeatTicks = 300;
		public const int TicketWaitTicks = 125;
		public const int NumbersEveryTicks = 250;

		// Learned knobs (tools/ai/learnables.yaml, ranks 468-474), read through RefineryLearn.Resolve.
		public const string MaxWaitKey = "repair.max_wait_ticks";
		public const string PadLimitKey = "repair.pad_limit_ticks";
		public const string MarginKey = "repair.swap_margin_ticks";
		public const string CooldownKey = "repair.jam_cooldown_ticks";
		public const string SquadAwayKey = "repair.squad_away_percent";
		public const string SquadPercentKey = "repair.squad_health_percent";
		public const string HitQuietKey = "repair.hit_quiet_ticks";

		public const int PriorMaxWaitTicks = 1500, MinMaxWaitTicks = 25, MaxMaxWaitTicks = 20000;
		public const int PriorPadLimitTicks = 2400, MinPadLimitTicks = 100, MaxPadLimitTicks = 30000;
		public const int PriorMarginTicks = 40, MinMarginTicks = 0, MaxMarginTicks = 2000;
		public const int PriorCooldownTicks = 600, MinCooldownTicks = 0, MaxCooldownTicks = 6000;
		public const int PriorSquadAwayPercent = 30, MinSquadAwayPercent = 5, MaxSquadAwayPercent = 60;
		public const int PriorSquadPercent = 40, MinSquadPercent = 5, MaxSquadPercent = 90;
		public const int PriorHitQuietTicks = 150, MinHitQuietTicks = 0, MaxHitQuietTicks = 3000;

		sealed class Knobs
		{
			public int MaxWait, PadLimit, Margin, Cooldown, HitQuiet;
		}

		// One unit from the moment it joins until its exit is settled.
		sealed class Entry
		{
			public uint Id;
			public SquadCA Squad;          // the squad it is away from (kept when it is routed again); null = the idle pool
			public uint Depot;             // 0 = none (a unit on its way to a mobile repairer that was hit)
			public bool Near;              // RepairableNear building
			public bool Pad;               // queued at the depot's RepairPadService; false = in the own direct ledger
			public RepairRelease Exit;     // None = stays
			public bool WasHit;
			public int LastHp;
			public int ProgressTick;       // joined, or last health rise
			public bool Ordered;           // the repair order was queued
			public int OrderTick;

			// Only with Pad: what this bot has seen of the unit's visit.
			public bool Joined;
			public bool Holding;
			public int Losses;
			public bool Lost;              // its depot is lost or never took it, so it is routed again
			public bool Retried;           // it was routed again once because no visit began
		}

		sealed class PlayerState
		{
			public readonly RepairDepotRegistry Registry = new();
			public readonly Dictionary<uint, Entry> Units = new();
			public readonly Queue<Entry> Fresh = new();
			public readonly Queue<Entry> Turn = new();
			public readonly Queue<RepairDepotLedger> Round = new();
			public readonly RepairBacklog Hits = new();
			public readonly RepairBacklog Leaving = new();
			public readonly RepairBacklog Offers = new();
			public readonly HashSet<uint> Offered = new();
			public readonly Dictionary<uint, int> BlockedUntil = new();
			public readonly RepairTickBudget Work = new(WorkPerTick);
			public readonly RepairTickBudget Looks = new(LooksPerTick);
			public readonly RepairTickBudget CellChecks = new(CellChecksPerTick);
			public Knobs Knobs;
			public bool Registered;
			public int NextRound;
			public int NextNumbers;
		}

		static readonly ConditionalWeakTable<Player, PlayerState> States = new();

		// The module is enabled: from now on it services the queue every tick. Until then nobody hands units over.
		public static void Register(Player owner) => States.GetValue(owner, _ => new PlayerState()).Registered = true;

		public static bool IsRegistered(Player owner) => StateOf(owner) != null;

		static PlayerState StateOf(Player owner) => States.TryGetValue(owner, out var s) && s.Registered ? s : null;

		// The module is disabled: every unit is released, so no lease outlives the queue. A unit without squad and lease is not in
		// activeUnits (HandOverForRepair), so SquadManagerBotModuleCA.FindNewUnits takes it up at its next role pass. Its last order
		// stands until its new owner gives one.
		public static void Unregister(Player owner, IBotUnitLeases leases)
		{
			if (!States.TryGetValue(owner, out var s))
				return;

			foreach (var id in s.Units.Keys)
				if (owner.World.GetActorById(id) is { IsDead: false } a)
					BotMissionLease.EndExact(leases, a, LeaseOwner, BotLeasePurpose.Repair);

			States.Remove(owner);
		}

		// ---- ways in

		// True while the unit is queued, offered, leaving, or in the quiet time after a hit. The idle scan leaves such a unit alone.
		public static bool IsBusy(Actor unit)
		{
			var s = StateOf(unit.Owner);
			return s != null && (s.Units.ContainsKey(unit.ActorID) || s.Offered.Contains(unit.ActorID) || IsBlocked(s, unit));
		}

		static bool IsBlocked(PlayerState s, Actor unit) =>
			s.BlockedUntil.TryGetValue(unit.ActorID, out var until) && unit.World.WorldTick < until;

		// The idle scan's way in: the unit joins as soon as the work budget reaches it. Costs no engine work here.
		public static void Offer(Actor unit)
		{
			var s = StateOf(unit.Owner);
			if (s != null && !IsBusy(unit) && s.Offered.Add(unit.ActorID))
				s.Offers.Add(unit.ActorID);
		}

		// A squad gives a damaged member up for repair: only at or below the learned percent of its health, and within the squad share.
		// Every squad route passes here (squad pass, retreat, fire response).
		// False = nothing changed: the unit is still in its squad and keeps its order.
		public static bool TryDispatch(SquadCA squad, Actor unit)
		{
			var s = StateOf(unit.Owner);
			if (s == null || unit.IsDead || !unit.IsInWorld || s.Units.ContainsKey(unit.ActorID) || IsBlocked(s, unit) || !IsDamaged(unit)
				|| !IsBadlyDamaged(unit, SquadHealthPercent(unit.Owner)))
				return false;

			var member = FindMember(squad, unit);
			if (member == null || ShareLeft(squad, unit.Owner) <= 0)
				return false;

			if (!s.Work.Take(unit.World.WorldTick))
			{
				Record(unit.World, unit.Owner, "repair_queue_deferred", "budget", unit, null);
				return false;
			}

			if (!Join(s, squad, unit))
				return false;

			squad.SquadManager.HandOverForRepair(squad, member);
			return true;
		}

		// How many more units this squad may send now: the learned share of its units, less the ones already away.
		public static int ShareLeft(SquadCA squad, Player owner)
		{
			var s = StateOf(owner);
			if (s == null)
				return 0;

			var inSquad = 0;
			foreach (var w in squad.Units)
				if (w?.Actor is { IsDead: false })
					inSquad++;

			var away = 0;
			foreach (var e in s.Units.Values)
				if (e.Squad == squad)
					away++;

			return RepairSquadShare.Left(inSquad, away,
				RefineryLearn.Resolve(ProviderOf(owner), SquadAwayKey, PriorSquadAwayPercent, MinSquadAwayPercent, MaxSquadAwayPercent));
		}

		// The learned percent of max health at or below which a squad gives a member up.
		public static int SquadHealthPercent(Player owner) =>
			RefineryLearn.Resolve(ProviderOf(owner), SquadPercentKey, PriorSquadPercent, MinSquadPercent, MaxSquadPercent);

		// A hit on a unit that holds our Repair lease, whatever the unit is: queued, or on its way to a mobile repairer.
		// Only recorded here; the next service pass releases the unit and moves it, ahead of all other work and whatever ledger is due.
		public static void NoteHit(Actor unit)
		{
			var s = StateOf(unit.Owner);
			if (s == null)
				return;

			if (!s.Units.TryGetValue(unit.ActorID, out var e))
			{
				if (BotUnitLeases.Of(unit.Owner)?.LeaseOf(unit) is not { Owner: LeaseOwner, Purpose: BotLeasePurpose.Repair })
					return;

				e = new Entry { Id = unit.ActorID };
				s.Units.Add(e.Id, e);
			}

			MarkHit(s, e, unit.Owner, unit.World.WorldTick);
		}

		static void MarkHit(PlayerState s, Entry e, Player owner, int tick)
		{
			s.Knobs ??= ReadKnobs(owner);
			s.BlockedUntil[e.Id] = tick + s.Knobs.HitQuiet;
			s.NextRound = tick;
			s.Hits.AddOnce(e.Id);
			e.WasHit = true;
			if (e.Exit == RepairRelease.None)
				e.Exit = RepairRelease.Hit;
		}

		// Claims the unit and puts it in the ledger of its depot. False = nothing changed.
		// A squad's unit goes over by an exact transfer of the squad's own lease, so there is no moment without an owner and no
		// refusal after the squad has let go.
		static bool Join(PlayerState s, SquadCA squad, Actor unit)
		{
			var world = unit.World;
			var tick = world.WorldTick;
			var leases = BotUnitLeases.Of(unit.Owner);
			var depot = FindRepairTarget(unit, out var near);
			if (leases == null || depot == null)
				return false;

			// null = the depot's own queue.
			var ledger = LedgerFor(s, unit, depot, near);
			if (ledger == null ? !PadsOf(world).CanJoin(unit, depot) : !ledger.CanEnqueue(unit.ActorID, tick))
				return false;

			var claimed = squad != null && leases.LeaseOf(unit) is { Owner: nameof(SquadManagerBotModuleCA), Purpose: BotLeasePurpose.Squad } held
				? leases.TransferLease(unit, held.Owner, held.Token, LeaseOwner, BotLeasePurpose.Repair, LeaseHeartbeatTicks) > 0
				: leases.TryClaim(unit, LeaseOwner, BotLeasePurpose.Repair, LeaseHeartbeatTicks);
			if (!claimed)
			{
				Record(world, unit.Owner, "repair_queue_refused", "lease", unit, depot);
				return false;
			}

			var e = new Entry { Id = unit.ActorID, Squad = squad };
			Enter(s, e, unit, depot, near, ledger);
			s.Units.Add(e.Id, e);
			s.Fresh.Enqueue(e);
			Record(world, unit.Owner, "repair_queue_enqueue", e.Pad ? "depot" : "direct", unit, depot);
			return true;
		}

		static RepairPadService PadsOf(World world) => world.WorldActor.TraitOrDefault<RepairPadService>();

		// The bot's own ledger for a unit that does not queue for the pad; null = it queues at the depot, with everybody else.
		static RepairDepotLedger LedgerFor(PlayerState s, Actor unit, Actor depot, bool near) =>
			IsDirect(unit, near) || PadsOf(unit.World)?.UsesQueue(depot) != true ? s.Registry.Ledger(depot.ActorID, true) : null;

		// The caller has checked that the unit may join, and holds the lease.
		static void Enter(PlayerState s, Entry e, Actor unit, Actor depot, bool near, RepairDepotLedger ledger)
		{
			var tick = unit.World.WorldTick;
			var health = unit.Trait<IHealth>();
			ledger?.Enqueue(e.Id, tick, (int)health.DamageState);
			e.Depot = depot.ActorID;
			e.Near = near;
			e.Pad = ledger == null;
			e.Exit = RepairRelease.None;
			e.LastHp = health.HP;
			e.ProgressTick = tick;
			e.Ordered = false;
			e.Joined = false;
			e.Holding = false;
			e.Lost = false;
			e.Losses = e.Pad ? PadsOf(unit.World).VisitOf(unit)?.Losses ?? 0 : 0;
			s.NextRound = tick;
		}

		// ---- the service pass (every tick, from UnitRepairBotModule.BotTick)

		public static void Service(IBot bot, World world, Player owner)
		{
			var s = StateOf(owner);
			var leases = BotUnitLeases.Of(owner);
			if (s == null || leases == null)
				return;

			var tick = world.WorldTick;

			// 1. Units that leave, hit ones first; then the units the idle scan offered.
			s.Hits.Run(s.Work, tick, id => Settle(bot, world, owner, leases, s, id));
			s.Leaving.Run(s.Work, tick, id => Settle(bot, world, owner, leases, s, id));
			s.Offers.Run(s.Work, tick, id => TakeOffer(world, owner, leases, s, id));

			// 2. One ledger per tick. A round visits every ledger once.
			if (s.Round.Count == 0 && tick >= s.NextRound)
			{
				s.NextRound = tick + RoundEveryTicks;
				s.Knobs = ReadKnobs(owner);
				SendPadNumbers(bot, owner, s, tick);
				foreach (var id in s.BlockedUntil.Where(p => p.Value <= tick).Select(p => p.Key).ToList())
					s.BlockedUntil.Remove(id);

				foreach (var ledger in s.Registry.All())
					s.Round.Enqueue(ledger);
			}

			if (s.Round.Count > 0)
			{
				DecideLedger(world, owner, s, s.Round.Dequeue());
				if (s.Round.Count == 0)
					s.Registry.Prune(tick);
			}

			// 3. Look at the queued units in turn, new ones first.
			while (s.Fresh.Count > 0 && s.Looks.Take(tick))
				LookAt(bot, world, owner, leases, s, s.Fresh.Dequeue());

			for (var n = s.Turn.Count; n > 0 && s.Looks.Take(tick); n--)
				LookAt(bot, world, owner, leases, s, s.Turn.Dequeue());
		}

		static void TakeOffer(World world, Player owner, IBotUnitLeases leases, PlayerState s, uint id)
		{
			s.Offered.Remove(id);
			var unit = world.GetActorById(id);
			if (unit == null || unit.IsDead || !unit.IsInWorld || unit.Owner != owner || !unit.IsIdle || !IsDamaged(unit)
				|| s.Units.ContainsKey(id) || IsBlocked(s, unit) || BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner))
				return;

			Join(s, null, unit);
		}

		// The numbers of this bot's depots. They are learned on the host only, so every client gets them by order.
		static void SendPadNumbers(IBot bot, Player owner, PlayerState s, int tick)
		{
			var wanted = new RepairPadNumbers(s.Knobs.MaxWait, s.Knobs.Margin, s.Knobs.PadLimit, s.Knobs.Cooldown).Clamped();
			if (tick < s.NextNumbers || owner.PlayerActor.TraitOrDefault<RepairPadOwnerNumbers>() is not { } numbers || numbers.Current == wanted)
				return;

			s.NextNumbers = tick + NumbersEveryTicks;
			bot.QueueOrder(new Order(RepairPadNumbers.OrderName, owner.PlayerActor, false) { TargetString = wanted.Encode() });
		}

		// Who leaves a direct ledger. Reads the stored verdict of each unit; the only actor read is the depot.
		static void DecideLedger(World world, Player owner, PlayerState s, RepairDepotLedger ledger)
		{
			if (!DepotUsable(owner, world.GetActorById(ledger.DepotId)))
			{
				s.Leaving.AddBatch(ledger.Drain());
				return;
			}

			var gone = ledger.Step(world.WorldTick, s.Knobs.PadLimit, s.Knobs.Cooldown,
				q => RepairExitRule.StateOf(s.Units.TryGetValue(q.UnitId, out var e) ? e.Exit : RepairRelease.Gone));

			foreach (var list in new[] { gone.Repaired, gone.Gone, gone.Released })
				foreach (var id in list)
					if (!s.Units.TryGetValue(id, out var e) || !e.WasHit)
						s.Leaving.Add(id);
		}

		static void LookAt(IBot bot, World world, Player owner, IBotUnitLeases leases, PlayerState s, Entry e)
		{
			// Settled since its last turn (a unit that joins again gets a new entry).
			if (!s.Units.TryGetValue(e.Id, out var current) || current != e)
				return;

			s.Turn.Enqueue(e);
			var depot = world.GetActorById(e.Depot);
			if (e.Pad)
			{
				LookAtPad(bot, world, owner, leases, s, e, depot);
				return;
			}

			// Already leaving, or its depot is lost: the ledger pass and the backlog have it.
			if (e.Exit != RepairRelease.None || !s.Registry.Ledger(e.Depot, true).Contains(e.Id) || !DepotUsable(owner, depot))
				return;

			e.Exit = Judge(world, owner, leases, s, e);
			if (e.Exit != RepairRelease.None)
			{
				s.NextRound = world.WorldTick;
				return;
			}

			OrderRepair(bot, world, owner, s, e, world.GetActorById(e.Id), depot);
		}

		// A unit in a depot's own queue. The visit is read, never changed; a unit that has to leave gets its order from Settle.
		static void LookAtPad(IBot bot, World world, Player owner, IBotUnitLeases leases, PlayerState s, Entry e, Actor depot)
		{
			// Already leaving: the backlog has it.
			if (e.Exit != RepairRelease.None || e.Lost)
				return;

			var tick = world.WorldTick;
			var pads = PadsOf(world);
			if (!DepotUsable(owner, depot) || !pads.UsesQueue(depot))
			{
				e.Lost = true;
				s.Leaving.AddOnce(e.Id);
				return;
			}

			e.Exit = Judge(world, owner, leases, s, e);
			var unit = world.GetActorById(e.Id);
			if (e.Exit == RepairRelease.None)
			{
				if (!e.Ordered)
				{
					OrderRepair(bot, world, owner, s, e, unit, depot);
					return;
				}

				var visit = pads.VisitOf(unit);
				if (visit != null && visit.Host == depot)
					FollowVisit(world, owner, s, e, visit);
				else if (e.Joined)
					e.Exit = RepairRelease.Gone;
				else if (tick - e.OrderTick > TicketWaitTicks)
				{
					// The order did not reach the queue: try once more, then give up.
					if (e.Retried)
						e.Exit = RepairRelease.Stale;
					else
					{
						e.Retried = true;
						e.Lost = true;
						s.Leaving.AddOnce(e.Id);
						return;
					}
				}
			}

			// A unit that was hit is on the hit list already.
			if (e.Exit != RepairRelease.None && !e.WasHit)
				s.Leaving.AddOnce(e.Id);
		}

		static void FollowVisit(World world, Player owner, PlayerState s, Entry e, RepairPadVisit visit)
		{
			e.Joined = true;
			if (visit.Losses > e.Losses)
			{
				e.Losses = visit.Losses;
				e.Exit = visit.LastLoss == RepairPadLoss.Stalled ? RepairRelease.Stalled : RepairRelease.Rejoin;
				if (e.Exit == RepairRelease.Stalled)
					s.BlockedUntil[e.Id] = world.WorldTick + RepairStall.StallTicks;

				return;
			}

			if (visit.Holder == e.Holding)
				return;

			e.Holding = visit.Holder;
			if (e.Holding)
				Record(world, owner, "repair_queue_promote", visit.Overdue ? "overdue" : "eta", visit.Unit, visit.Host);
			else
				Record(world, owner, "repair_queue_swap", "eta_margin", visit.Unit, visit.Host);
		}

		// Does the unit stay? Renews its lease.
		static RepairRelease Judge(World world, Player owner, IBotUnitLeases leases, PlayerState s, Entry e)
		{
			var tick = world.WorldTick;
			var unit = world.GetActorById(e.Id);
			if (unit == null || unit.IsDead || !unit.IsInWorld || unit.Owner != owner)
				return RepairRelease.Gone;

			var health = unit.Trait<IHealth>();
			if (health.DamageState <= DamageState.Undamaged)
				return RepairRelease.Repaired;

			if (BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner))
				return RepairRelease.Preempted;

			// A health fall is the fallback; NoteHit is the first signal and also sees a hit that healing hides.
			if (health.HP < e.LastHp)
			{
				e.LastHp = health.HP;
				MarkHit(s, e, owner, tick);
				return RepairRelease.Hit;
			}

			if (health.HP > e.LastHp)
			{
				e.LastHp = health.HP;
				e.ProgressTick = tick;
			}

			// The depot's own queue watches the pad time itself.
			if (!e.Pad && tick - e.ProgressTick > s.Knobs.PadLimit)
				return RepairRelease.Stale;

			if (!leases.TryClaim(unit, LeaseOwner, BotLeasePurpose.Repair, LeaseHeartbeatTicks))
				return RepairRelease.Stale;

			return RepairRelease.None;
		}

		// ---- orders to queued units

		static void OrderRepair(IBot bot, World world, Player owner, PlayerState s, Entry e, Actor unit, Actor depot)
		{
			if (e.Ordered || !s.Work.Take(world.WorldTick))
				return;

			var name = RepairOrderRule.NameFor(e.Near);
			bot.QueueOrder(new Order(name, unit, Target.FromActor(depot), false));
			e.Ordered = true;
			e.OrderTick = world.WorldTick;
			Record(world, owner, "repair_order", e.Near ? "repair_near" : e.Pad ? "depot" : "repair_direct", unit, depot);
		}

		// ---- ways out

		// One unit that leaves: it was hit, it left its ledger, or its depot is lost. The caller has paid one unit of work for all of it.
		// A unit that is named twice is settled once: the second time it is not queued any more, or it is queued anew and stays.
		static void Settle(IBot bot, World world, Player owner, IBotUnitLeases leases, PlayerState s, uint id)
		{
			if (!s.Units.TryGetValue(id, out var e))
				return;

			if (e.Pad)
			{
				if (e.Exit == RepairRelease.None && !e.Lost)
					return;
			}
			else if (e.Depot != 0)
			{
				var ledger = s.Registry.Ledger(e.Depot, true);
				if (e.Exit == RepairRelease.None && ledger.Contains(id))
					return;

				RepairLedgerExit.Take(ledger, id, world.WorldTick);
			}

			var unit = world.GetActorById(id);
			var depot = e.Depot == 0 ? null : world.GetActorById(e.Depot);
			if (unit == null || unit.IsDead || BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner))
			{
				// Dead, or somebody else has it: its lease and its orders are not ours.
				s.Units.Remove(id);
				Record(world, owner, "repair_queue_released", unit is { IsDead: false } ? "preempted" : "gone", unit, depot);
				return;
			}

			var action = unit.Owner != owner || !unit.IsInWorld ? RepairExitAction.Release : RepairExitRule.For(e.Exit, e.WasHit);
			if (action == RepairExitAction.Reroute)
			{
				if (RouteAgain(s, leases, e, unit))
				{
					Record(world, owner, "repair_queue_reroute", DepotUsable(owner, depot) ? "no_visit" : "depot_gone", unit, world.GetActorById(e.Depot));
					return;
				}

				action = RepairExitAction.Stop;
			}

			Order order = null;
			if (action == RepairExitAction.Stop)
				order = new Order("Stop", unit, false);
			else if (action == RepairExitAction.MoveAway && AwayCell(world, owner, s, unit, depot) is CPos cell)
				order = new Order("Move", unit, Target.FromCell(world, cell), false);

			BotMissionLease.OrderThenRelease(bot.QueueOrder, leases, unit, LeaseOwner, order, BotLeasePurpose.Repair);
			s.Units.Remove(id);
			Record(world, owner, "repair_queue_released", ReasonOf(e.Exit), unit, depot);
		}

		static bool RouteAgain(PlayerState s, IBotUnitLeases leases, Entry e, Actor unit)
		{
			if (!IsDamaged(unit))
				return false;

			var depot = FindRepairTarget(unit, out var near);
			if (depot == null)
				return false;

			var ledger = LedgerFor(s, unit, depot, near);
			if (ledger == null ? !PadsOf(unit.World).CanJoin(unit, depot) : !ledger.CanEnqueue(e.Id, unit.World.WorldTick))
				return false;

			if (!leases.TryClaim(unit, LeaseOwner, BotLeasePurpose.Repair, LeaseHeartbeatTicks))
				return false;

			Enter(s, e, unit, depot, near, ledger);
			return true;
		}

		// Where a hit unit goes: on to the waiting area while it is still outside it, else home. null = it has no home it can reach.
		static CPos? AwayCell(World world, Player owner, PlayerState s, Actor unit, Actor depot)
		{
			if (depot != null)
			{
				var rect = RepairPadService.RectOf(depot);
				var number = 0;
				if (RepairExitRule.TowardDepot(DepotUsable(owner, depot), rect.Gap(unit.Location.X, unit.Location.Y))
					&& PickSpot(world, s, rect, HomeOf(owner), unit, ref number) is CPos cell)
					return cell;
			}

			return HomeFor(world, owner, s, unit);
		}

		// The own base centre, else the own start. A unit that has no path there (a ship) gets a cell near the base it can reach.
		static CPos? HomeFor(World world, Player owner, PlayerState s, Actor unit)
		{
			var home = HomeOf(owner);
			var mobile = unit.TraitOrDefault<Mobile>();
			foreach (var cell in new[] { home, owner.HomeLocation })
				if (world.Map.Contains(cell) && (mobile == null || mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, unit.Location, cell)))
					return cell;

			var number = 0;
			return PickSpot(world, s, new RepairRect(home.X, home.Y, home.X, home.Y), unit.Location, unit, ref number);
		}

		static CPos HomeOf(Player owner)
		{
			// The base centre is (0,0) until the base builder has reported it.
			foreach (var manager in owner.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>())
				if (!manager.IsTraitDisabled && manager.DesireHome != CPos.Zero)
					return manager.DesireHome;

			return owner.HomeLocation;
		}

		// The place search of the depot queue, paid by this bot. It passes over the cells that waiting units hold.
		static CPos? PickSpot(World world, PlayerState s, RepairRect around, CPos home, Actor unit, ref int number)
		{
			var pads = PadsOf(world);
			return RepairPadService.PickSpot(world, around, home, unit, cell => pads?.IsReserved(cell) == true, s.CellChecks, ref number);
		}

		// ---- facts

		public static bool IsBadlyDamaged(Actor unit, int percent) =>
			unit.TraitOrDefault<IHealth>() is { } health && RepairThreshold.Reached(health.HP, health.MaxHP, percent);

		static bool IsDamaged(Actor unit) =>
			unit.TraitOrDefault<IHealth>() is { DamageState: > DamageState.Undamaged and < DamageState.Dead };

		static bool DepotUsable(Player owner, Actor depot) =>
			RepairDepotRule.Usable(depot != null, depot == null || depot.IsDead, depot != null && depot.IsInWorld,
				depot != null && BotTeam.SameTeam(owner, depot.Owner));

		// The repair building of a damaged unit: RepairableNear first, then a Repairable depot, as UnitRepairBotModule ranked them.
		// The engine returns allied buildings too. A building the unit has no path to does not count; aircraft need none.
		// RepairableNear is for ships, and its yards stand on water, so the yard's own cell answers for the water around it.
		static Actor FindRepairTarget(Actor unit, out bool near)
		{
			near = true;
			var building = unit.TraitOrDefault<RepairableNear>()?.FindRepairBuilding(unit);
			if (building != null && HasPathTo(unit, building))
				return building;

			near = false;
			var depot = unit.TraitOrDefault<Repairable>()?.FindRepairBuilding(unit);
			return depot != null && HasPathTo(unit, depot) ? depot : null;
		}

		static bool HasPathTo(Actor unit, Actor building) =>
			unit.TraitOrDefault<Mobile>() is not { } mobile
			|| mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, unit.Location, unit.World.Map.CellContaining(building.CenterPosition));

		// Aircraft are repaired by their own trait, so they do not queue for the pad.
		static bool IsDirect(Actor unit, bool near) => near || unit.Info.HasTraitInfo<AircraftInfo>();

		static UnitWposWrapper FindMember(SquadCA squad, Actor unit)
		{
			foreach (var w in squad.Units)
				if (w?.Actor == unit)
					return w;

			return null;
		}

		static IBotLearnedKnobs ProviderOf(Player owner) => owner.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();

		static Knobs ReadKnobs(Player owner)
		{
			var provider = ProviderOf(owner);
			return new Knobs
			{
				MaxWait = RefineryLearn.Resolve(provider, MaxWaitKey, PriorMaxWaitTicks, MinMaxWaitTicks, MaxMaxWaitTicks),
				PadLimit = RefineryLearn.Resolve(provider, PadLimitKey, PriorPadLimitTicks, MinPadLimitTicks, MaxPadLimitTicks),
				Margin = RefineryLearn.Resolve(provider, MarginKey, PriorMarginTicks, MinMarginTicks, MaxMarginTicks),
				Cooldown = RefineryLearn.Resolve(provider, CooldownKey, PriorCooldownTicks, MinCooldownTicks, MaxCooldownTicks),
				HitQuiet = RefineryLearn.Resolve(provider, HitQuietKey, PriorHitQuietTicks, MinHitQuietTicks, MaxHitQuietTicks),
			};
		}

		static string ReasonOf(RepairRelease reason)
		{
			switch (reason)
			{
				case RepairRelease.Repaired: return "repaired";
				case RepairRelease.Gone: return "gone";
				case RepairRelease.Hit: return "hit";
				case RepairRelease.Stale: return "stale";
				case RepairRelease.Rejoin: return "pad_clock";
				case RepairRelease.Stalled: return "stalled";
				default: return "no_depot";
			}
		}

		// BOT-DECISION-LOG-01: one row per repair decision. Observation only; does nothing when the sink is off.
		static void Record(World world, Player owner, string decision, string reason, Actor unit, Actor target)
		{
			if (unit == null)
				return;

			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_repair")
				.Int("seat", Array.IndexOf(world.Players, owner))
				.Str("topic", "unit_repair")
				.Str("decision", decision)
				.Str("reason", reason)
				.Long("unit_id", unit.ActorID)
				.Str("unit", unit.Info.Name)
				.Long("target_id", target == null ? 0L : (long)target.ActorID));
		}
	}
}
