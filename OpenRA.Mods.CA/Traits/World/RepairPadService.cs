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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.CA.Activities;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// Where a waiting unit belongs now. None: it stays where it is.
	public enum RepairPadPlace { None, Cell, Pad }

	public enum RepairPadLoss { None, Stalled, Jam }

	// One unit in the queue of one depot, from its turn in its own order list until it leaves the pad.
	// The bot adapter reads this and never changes it.
	public sealed class RepairPadVisit
	{
		public Actor Unit { get; internal set; }
		public Actor Host { get; internal set; }
		public Player HostOwner { get; internal set; }  // when it joined
		public WaitForRepairPad Activity { get; internal set; }
		public bool Holder { get; internal set; }
		public bool Overdue { get; internal set; }     // became the holder because it had waited too long
		public Resupply Resupply { get; internal set; } // on the pad: exactly this native order is served, no other one
		public bool HandedOver => Resupply != null;
		public int Losses { get; internal set; }       // how often it lost the pad
		public RepairPadLoss LastLoss { get; internal set; }
		public CPos? Cell { get; internal set; }

		internal int Generation;
		internal int Checksum;
		internal int Eta;
		internal int SpotNumber;
		internal int NextTry;
		internal int BestDistance;
		internal int ProgressTick;
		internal int LastHp;
	}

	[TraitLocation(SystemActors.World)]
	[Desc("One queue per vehicle repair depot, shared by every player who may use the depot.",
		"Ground units with Repairable wait near the depot until it is their turn.")]
	public class RepairPadServiceInfo : TraitInfo
	{
		[Desc("Depots owned by these bot types have no queue: every visitor drives straight onto the pad.")]
		public readonly FrozenSet<string> NativeOwnerBotTypes = FrozenSet<string>.Empty;

		public override object Create(ActorInitializer init) { return new RepairPadService(init.World, this); }
	}

	// REPAIR-QUEUE-HUMAN-01. The order of the queue is RepairDepotLedger's: earliest estimated arrival first, with a longest wait,
	// a swap margin and a pad limit. The four numbers belong to the depot's owner (RepairPadOwnerNumbers).
	//
	// This trait runs on every client, so it reads synced state only: never a learned value, a lease or a squad.
	// A visit begins when the unit reaches its repair order (WaitForRepairPad) and ends when the unit does something else, is
	// finished, or is gone. There is no limit on the number of units; what a budget does not reach waits for the next tick.
	public class RepairPadService : ITick, ISync, IRepairApproach
	{
		// Fixed safety budgets and timers.
		public const int DecisionsPerTick = 8;
		public const int LooksPerTick = 64;
		public const int CellChecksPerTick = 256;
		public const int DecideEveryTicks = 10;
		public const int NoCellRetryTicks = 250;
		public const int GatherChecksPerTick = 64;

		sealed class Pad
		{
			public Actor Host;
			public Player Owner;
			public RepairDepotLedger Ledger;
			public RepairPadNumbers Numbers;
			public int NextDecision;
		}

		readonly RepairPadServiceInfo info;
		readonly FrozenSet<string> depots;
		readonly List<Pad> pads = new();
		readonly Dictionary<uint, Pad> padOf = new();
		readonly Dictionary<uint, RepairPadVisit> visits = new();
		readonly Dictionary<CPos, uint> reserved = new();
		readonly Queue<RepairPadVisit> fresh = new();
		readonly Queue<RepairPadVisit> turn = new();
		readonly RepairTickBudget looks = new(LooksPerTick);
		readonly RepairTickBudget cellChecks = new(CellChecksPerTick);
		readonly RepairTickBudget gatherChecks = new(GatherChecksPerTick);
		int nextPad;
		int nextGeneration;

		// See RepairPadChecksum. Both are 0 when nobody queues.
		[VerifySync]
		int visitChecksum;

		[VerifySync]
		int padChecksum;

		public RepairPadService(World world, RepairPadServiceInfo info)
		{
			this.info = info;
			depots = BaseBuilderBotModuleCA.RepairDepotsAtLoad(world.Map.Rules);
		}

		// ---- questions; none of these changes anything

		// Service depots and repair pads for ground vehicles only (the depot test of DEPOT-ONE), so not hospitals.
		public bool IsDepot(Actor host) => depots.Contains(host.Info.Name);

		// The owner of the depot decides, for every visitor.
		public bool UsesQueue(Actor host) => IsDepot(host) && !(host.Owner.IsBot && info.NativeOwnerBotTypes.Contains(host.Owner.BotType));

		// The depot serves this unit, and the unit needs something it can get there.
		public bool CanServe(Actor unit, Actor host)
		{
			if (!RepairDepotRule.Usable(host != null, host == null || host.IsDead, host != null && host.IsInWorld,
				host != null && host.Owner.IsAlliedWith(unit.Owner)))
				return false;

			if (unit.TraitOrDefault<Repairable>()?.Info.RepairActors.Contains(host.Info.Name) == true
				&& unit.TraitOrDefault<IHealth>() is { DamageState: > DamageState.Undamaged })
				return true;

			return unit.TraitOrDefault<Rearmable>() is { } rearmable && rearmable.Info.RearmActors.Contains(host.Info.Name)
				&& rearmable.RearmableAmmoPools.Any(p => !p.HasFullAmmo);
		}

		public RepairPadVisit VisitOf(Actor unit) => visits.GetValueOrDefault(unit.ActorID);

		// False after the unit has lost this pad, until its waiting time is over.
		public bool CanJoin(Actor unit, Actor host) =>
			UsesQueue(host) && CanServe(unit, host)
			&& !(padOf.TryGetValue(host.ActorID, out var pad) && pad.Ledger.IsSuspended(unit.ActorID, unit.World.WorldTick));

		// The display (RepairQueueDisplay) asks these. Nothing in them creates or changes a queue.
		public bool InUse => visits.Count > 0;

		public int CountOf(Actor host) => padOf.TryGetValue(host.ActorID, out var pad) ? pad.Ledger.Count : 0;

		// 0: the unit does not queue for this depot.
		public int PlaceOf(Actor unit, Actor host) => padOf.TryGetValue(host.ActorID, out var pad)
			? pad.Ledger.PlaceOf(unit.ActorID, host.World.WorldTick, pad.Numbers.MaxWait, EtaOf) : 0;

		public bool IsSuspended(Actor unit, Actor host) =>
			padOf.TryGetValue(host.ActorID, out var pad) && pad.Ledger.IsSuspended(unit.ActorID, unit.World.WorldTick);

		// Everybody who queues for this depot, in the order in which they would get the pad now.
		public List<RepairPadVisit> QueueOf(Actor host)
		{
			var queue = new List<RepairPadVisit>();
			if (padOf.TryGetValue(host.ActorID, out var pad))
				foreach (var entry in pad.Ledger.InOrder(host.World.WorldTick, pad.Numbers.MaxWait, EtaOf))
					if (visits.TryGetValue(entry.UnitId, out var visit))
						queue.Add(visit);

			return queue;
		}

		public bool IsReserved(CPos cell) => reserved.ContainsKey(cell);

		// ---- the waiting step (called by Repairable and WaitForRepairPad)

		Activity IRepairApproach.BeforeResupply(Actor self, Actor host, bool queued)
		{
			if (!UsesQueue(host) || !CanServe(self, host))
				return null;

			var activity = new WaitForRepairPad(self, host, this);

			// The same order again: the unit keeps its place in the queue, or the pad.
			if (!queued && visits.TryGetValue(self.ActorID, out var visit) && visit.Host == host)
			{
				visit.Activity = activity;
				visit.Resupply = null;
				Approach(visit, self.World.WorldTick);
				Sign(visit);
			}

			return activity;
		}

		public void Join(Actor unit, Actor host, WaitForRepairPad activity)
		{
			if (visits.TryGetValue(unit.ActorID, out var old))
			{
				if (old.Activity == activity)
					return;

				End(old);
			}

			var tick = unit.World.WorldTick;
			var visit = new RepairPadVisit { Unit = unit, Host = host, HostOwner = host.Owner, Activity = activity, Generation = nextGeneration++ };
			visits.Add(unit.ActorID, visit);
			fresh.Enqueue(visit);
			visit.Eta = Eta(unit, host);
			Enqueue(PadFor(host), visit, tick);
			Sign(visit);
		}

		Pad PadFor(Actor host)
		{
			if (!padOf.TryGetValue(host.ActorID, out var pad))
			{
				pad = new Pad
				{
					Host = host,
					Owner = host.Owner,
					Ledger = new RepairDepotLedger(host.ActorID, false),
					Numbers = NumbersOf(host.Owner),
				};
				padOf.Add(host.ActorID, pad);
				pads.Add(pad);
			}

			return pad;
		}

		public RepairPadPlace Place(Actor unit, WaitForRepairPad activity, out CPos cell)
		{
			cell = CPos.Zero;
			if (!visits.TryGetValue(unit.ActorID, out var visit) || visit.Activity != activity)
			{
				// It had left the queue without finishing its order, for example in a transport: it joins again.
				Join(unit, activity.Host, activity);
				return RepairPadPlace.None;
			}

			if (visit.Holder)
				return RepairPadPlace.Pad;

			if (visit.Cell is not CPos held)
				return RepairPadPlace.None;

			cell = held;
			return RepairPadPlace.Cell;
		}

		public static bool OnPad(Actor unit, Actor host) =>
			RepairPad.OnPad((unit.CenterPosition - host.CenterPosition).HorizontalLengthSquared);

		// The holder stands on the pad. From here on the visit belongs to the native Resupply queued directly behind the waiting step.
		public void HandOver(Actor unit, WaitForRepairPad activity)
		{
			if (!visits.TryGetValue(unit.ActorID, out var visit) || visit.Activity != activity || !visit.Holder)
				return;

			visit.Resupply = activity.NextActivity as Resupply;
			visit.LastHp = HpOf(unit);
			var ledger = padOf[visit.Host.ActorID].Ledger;
			if (!ledger.Active.OnPad)
				ledger.MarkOnPad(unit.ActorID, unit.World.WorldTick);

			Sign(visit);
		}

		// The unit did not get to its cell. The search goes on behind it.
		public void CellFailed(Actor unit, WaitForRepairPad activity)
		{
			if (visits.TryGetValue(unit.ActorID, out var visit) && visit.Activity == activity)
			{
				FreeCell(visit);
				Sign(visit);
			}
		}

		// The waiting step is over. After the hand-over the visit goes on until the unit leaves the pad.
		public void Leave(Actor unit, WaitForRepairPad activity)
		{
			if (visits.TryGetValue(unit.ActorID, out var visit) && visit.Activity == activity && !visit.HandedOver)
				End(visit);
		}

		// ---- the service pass

		void ITick.Tick(Actor self)
		{
			// A unit whose waiting time has just ended may be without a depot entry until its next look, so both have to be empty.
			if (pads.Count == 0 && visits.Count == 0)
			{
				padChecksum = 0;
				fresh.Clear();
				turn.Clear();
				return;
			}

			var world = self.World;
			var tick = world.WorldTick;

			// 1. Depots that are gone or have a new owner, and the unit on each pad.
			for (var i = pads.Count - 1; i >= 0; i--)
			{
				var pad = pads[i];
				if (pad.Host.IsDead || !pad.Host.IsInWorld || pad.Host.Owner != pad.Owner)
					Close(pad, i);
				else if (pad.Ledger.Active is { } active && visits.TryGetValue(active.UnitId, out var holder))
					WatchHolder(pad, holder, tick);
			}

			// 2. Who gets the pad. Reads stored values only.
			var left = DecisionsPerTick;
			for (var n = pads.Count; n > 0 && left > 0; n--)
			{
				nextPad = nextPad >= pads.Count - 1 ? 0 : nextPad + 1;
				var pad = pads[nextPad];
				if (tick < pad.NextDecision)
					continue;

				left--;
				pad.NextDecision = tick + DecideEveryTicks;
				pad.Ledger.ExpireCooldowns(tick);
				if (pad.Ledger.Count == 0 && !pad.Ledger.HasCooldowns)
				{
					// Nobody queues and nobody is suspended: only depots in use are kept.
					RemovePad(nextPad--);
					continue;
				}

				Decide(pad, world, tick);
			}

			// 3. Look at the units in turn, new ones first.
			while (fresh.Count > 0 && looks.Take(tick))
				LookAt(fresh.Dequeue(), world, tick);

			for (var n = turn.Count; n > 0 && looks.Take(tick); n--)
				LookAt(turn.Dequeue(), world, tick);

			// One step per depot in use; the visits keep their own sum.
			padChecksum = nextPad;
			foreach (var pad in pads)
				padChecksum = unchecked(padChecksum + ChecksumOf(pad));
		}

		void WatchHolder(Pad pad, RepairPadVisit visit, int tick)
		{
			var unit = visit.Unit;
			if (unit.IsDead || !unit.IsInWorld)
			{
				End(visit);
				return;
			}

			// The order was stopped, replaced or finished. Only the ticket goes; what the unit does now is not ours.
			if (visit.HandedOver && !RepairPadOrder.IsServing(unit.CurrentActivity, visit.Resupply))
			{
				End(visit);
				return;
			}

			if (!CanServe(unit, pad.Host))
			{
				if (!pad.Host.Owner.IsAlliedWith(unit.Owner))
					CancelResupply(visit);

				End(visit);
				return;
			}

			var ledger = pad.Ledger;
			if (visit.HandedOver)
			{
				var hp = HpOf(unit);
				if (hp > visit.LastHp)
					ledger.NoteProgress(unit.ActorID, tick);

				visit.LastHp = hp;
			}
			else if (!ledger.Active.OnPad)
			{
				var distance = (unit.CenterPosition - pad.Host.CenterPosition).HorizontalLength;
				if (OnPad(unit, pad.Host))
					ledger.MarkOnPad(unit.ActorID, tick);
				else if (distance < visit.BestDistance)
				{
					visit.BestDistance = distance;
					visit.ProgressTick = tick;
				}
				else if (RepairStall.Stalled(visit.ProgressTick, tick) && MayLosePad(pad, unit))
				{
					Lose(pad, visit, RepairPadLoss.Stalled, tick + RepairStall.StallTicks);
					return;
				}
			}

			if (ledger.IsJammed(tick, pad.Numbers.PadLimit) && MayLosePad(pad, unit))
				Lose(pad, visit, RepairPadLoss.Jam, tick + pad.Numbers.Cooldown);
			else
				Sign(visit);
		}

		// A player's unit keeps a pad that nobody else waits for. A bot's unit always gives it up: its bot then takes it away.
		static bool MayLosePad(Pad pad, Actor unit) => unit.Owner.IsBot || pad.Ledger.Count > 1;

		void Lose(Pad pad, RepairPadVisit visit, RepairPadLoss loss, int until)
		{
			var unit = visit.Unit;
			pad.Ledger.Suspend(unit.ActorID, until);
			pad.NextDecision = 0;
			visit.Holder = false;
			visit.Overdue = false;
			visit.Losses++;
			visit.LastLoss = loss;
			visit.SpotNumber = 0;
			visit.NextTry = 0;
			if (visit.HandedOver)
				WaitAgain(pad, visit);

			Sign(visit);
		}

		// The holder stands on the pad in its native Resupply, which drives it off the pad when it is cancelled. It then waits again and
		// is repaired later; the orders the player queued behind the repair follow after that, once, as they were.
		void WaitAgain(Pad pad, RepairPadVisit visit)
		{
			var unit = visit.Unit;
			visit.Activity = new WaitForRepairPad(unit, pad.Host, this);
			RepairPadOrder.Repeat(unit, visit.Resupply, visit.Activity, new Resupply(unit, pad.Host, new WDist((int)RepairPad.Radius)));
			visit.Resupply = null;
		}

		// The unit may not stay on this pad. Its later orders go on.
		static void CancelResupply(RepairPadVisit visit)
		{
			var unit = visit.Unit;
			if (!unit.IsDead && RepairPadOrder.IsServing(unit.CurrentActivity, visit.Resupply))
				visit.Resupply.Cancel(unit, true);
		}

		void Decide(Pad pad, World world, int tick)
		{
			var ledger = pad.Ledger;
			var before = ledger.Active;
			if (before == null)
			{
				if (IsPadTaken(pad, world))
					return;

				// The owner's numbers of now count from here until the pad changes hands again.
				pad.Numbers = NumbersOf(pad.Owner);
				ledger.Promote(tick, pad.Numbers.MaxWait, EtaOf);
			}
			else if (ledger.Rebalance(tick, pad.Numbers.MaxWait, pad.Numbers.Margin, EtaOf))
			{
				pad.Numbers = NumbersOf(pad.Owner);
				if (visits.TryGetValue(before.UnitId, out var displaced))
				{
					displaced.Holder = false;
					displaced.Overdue = false;
					displaced.SpotNumber = 0;
					displaced.NextTry = 0;
					Sign(displaced);
				}
			}

			if (ledger.Active == null || ledger.Active == before || !visits.TryGetValue(ledger.Active.UnitId, out var next))
				return;

			FreeCell(next);
			next.Holder = true;
			next.Overdue = ledger.Active.PromotedOverdue;
			Approach(next, tick);
			Sign(next);
		}

		// A free cell near the depot for a unit that does not queue (GatherAtRepairDepot). It has its own small budget, so many new
		// units never delay the ones that wait for the pad. searching = the budget is spent; ask again next tick. null = there is none.
		public CPos? FindGatherCell(Actor unit, Actor host, ref int number, out bool searching)
		{
			var cell = PickSpot(unit.World, RectOf(host), host.Owner.HomeLocation, unit, IsReserved, gatherChecks, ref number);
			searching = cell == null && number < RepairWaitSpot.Count;
			return cell;
		}

		int EtaOf(RepairQueueEntry entry) => visits.TryGetValue(entry.UnitId, out var visit) ? visit.Eta : RepairEta.Never;

		// A unit that came without the queue (its own trait sent it, or the depot had no queue then) is being served on the pad.
		bool IsPadTaken(Pad pad, World world)
		{
			foreach (var actor in world.ActorMap.GetActorsAt(world.Map.CellContaining(pad.Host.CenterPosition)))
				if (actor != pad.Host && !visits.ContainsKey(actor.ActorID) && actor.CurrentActivity is Resupply && CanServe(actor, pad.Host))
					return true;

			return false;
		}

		void LookAt(RepairPadVisit visit, World world, int tick)
		{
			var unit = visit.Unit;

			// Ended since its last turn (a unit that joins again gets a new visit).
			if (visits.GetValueOrDefault(unit.ActorID) != visit)
				return;

			// The unit on the pad is watched every tick (WatchHolder).
			if (visit.HandedOver)
			{
				turn.Enqueue(visit);
				return;
			}

			if (unit.IsDead || !unit.IsInWorld || visit.Host.Owner != visit.HostOwner || !CanServe(unit, visit.Host) || !HasActivity(visit))
			{
				End(visit);
				return;
			}

			turn.Enqueue(visit);
			var pad = PadFor(visit.Host);

			visit.Eta = Eta(unit, visit.Host);
			if (!pad.Ledger.Contains(unit.ActorID))
				Enqueue(pad, visit, tick);

			if (!visit.Holder && visit.Cell == null && tick >= visit.NextTry)
				FindCell(visit, world, tick);

			Sign(visit);
		}

		void FindCell(RepairPadVisit visit, World world, int tick)
		{
			var unit = visit.Unit;
			var spot = PickSpot(world, RectOf(visit.Host), visit.Host.Owner.HomeLocation, unit, IsReserved, cellChecks, ref visit.SpotNumber);
			if (spot is CPos cell)
			{
				reserved[cell] = unit.ActorID;
				visit.Cell = cell;
			}
			else if (visit.SpotNumber >= RepairWaitSpot.Count)
			{
				// There is none. The unit stays where it is and keeps its place in the queue.
				visit.SpotNumber = 0;
				visit.NextTry = tick + NoCellRetryTicks;
			}
		}

		// An activity that is dropped before its first tick never says so.
		static bool HasActivity(RepairPadVisit visit)
		{
			if (visit.Unit.CurrentActivity == null)
				return false;

			foreach (var activity in visit.Unit.CurrentActivity.ActivitiesImplementing<WaitForRepairPad>())
				if (activity == visit.Activity)
					return true;

			return false;
		}

		static void Enqueue(Pad pad, RepairPadVisit visit, int tick)
		{
			// False while the unit is suspended here; its next turn tries again.
			if (pad.Ledger.Enqueue(visit.Unit.ActorID, tick, (int)(visit.Unit.TraitOrDefault<IHealth>()?.DamageState ?? DamageState.Undamaged)))
				pad.NextDecision = 0;
		}

		static void Approach(RepairPadVisit visit, int tick)
		{
			visit.BestDistance = int.MaxValue;
			visit.ProgressTick = tick;
		}

		void End(RepairPadVisit visit)
		{
			FreeCell(visit);
			visit.Holder = false;
			visits.Remove(visit.Unit.ActorID);
			visitChecksum = unchecked(visitChecksum - visit.Checksum);
			visit.Checksum = 0;
			if (padOf.TryGetValue(visit.Host.ActorID, out var pad) && pad.Ledger.Remove(visit.Unit.ActorID))
				pad.NextDecision = 0;
		}

		// The depot is gone or has a new owner: every ticket ends. The waiting units see the change themselves and go on with their next
		// order; the one on the pad is sent on. A depot that is gone ends its Resupply by itself.
		void Close(Pad pad, int index)
		{
			foreach (var id in pad.Ledger.Drain())
				if (visits.TryGetValue(id, out var visit))
				{
					if (!pad.Host.IsDead && pad.Host.IsInWorld)
						CancelResupply(visit);

					End(visit);
				}

			RemovePad(index);
		}

		void RemovePad(int index)
		{
			padOf.Remove(pads[index].Host.ActorID);
			pads.RemoveAt(index);
		}

		void FreeCell(RepairPadVisit visit)
		{
			if (visit.Cell is CPos cell)
				reserved.Remove(cell);

			visit.Cell = null;
		}

		// Exchanges the visit's part of the checksum. Called after every change of the visit or of its place in the queue.
		void Sign(RepairPadVisit visit)
		{
			var entry = padOf.TryGetValue(visit.Host.ActorID, out var pad) ? pad.Ledger.EntryOf(visit.Unit.ActorID) : null;
			var flags = (visit.Holder ? 1 : 0) | (visit.Overdue ? 2 : 0) | (visit.HandedOver ? 4 : 0) | (visit.Cell != null ? 8 : 0)
				| (entry != null ? 16 : 0) | (entry?.OnPad == true ? 32 : 0) | ((int)visit.LastLoss << 6);
			var now = RepairPadChecksum.Of([
				visit.Generation, (int)visit.Unit.ActorID, (int)visit.Host.ActorID, flags, visit.Losses, visit.Cell?.Bits ?? 0,
				visit.Eta, visit.SpotNumber, visit.NextTry, visit.BestDistance, visit.ProgressTick, visit.LastHp,
				entry?.Sequence ?? 0, entry?.EnqueuedTick ?? 0, entry?.PromotedTick ?? 0, entry?.ProgressTick ?? 0]);
			visitChecksum = unchecked(visitChecksum - visit.Checksum + now);
			visit.Checksum = now;
		}

		static int ChecksumOf(Pad pad) => RepairPadChecksum.Of([
			(int)pad.Host.ActorID, pad.Ledger.Count, (int)(pad.Ledger.Active?.UnitId ?? 0), pad.Ledger.CooldownChecksum, pad.NextDecision,
			pad.Numbers.MaxWait, pad.Numbers.Margin, pad.Numbers.PadLimit, pad.Numbers.Cooldown]);

		// ---- facts, shared with the bot adapter

		static RepairPadNumbers NumbersOf(Player owner) => owner.PlayerActor.TraitOrDefault<RepairPadOwnerNumbers>()?.Current ?? RepairPadNumbers.Defaults;

		static int HpOf(Actor unit) => unit.TraitOrDefault<IHealth>()?.HP ?? 0;

		static int Eta(Actor unit, Actor host) =>
			RepairEta.Ticks((unit.CenterPosition - host.CenterPosition).HorizontalLength,
				unit.TraitOrDefault<Mobile>()?.MovementSpeedForCell(unit.Location) ?? 0);

		public static RepairRect RectOf(Actor depot)
		{
			var size = depot.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
			var at = depot.Location;
			return new RepairRect(at.X, at.Y, at.X + size.X - 1, at.Y + size.Y - 1);
		}

		// The next free place from `number` on that this unit can stand on, enter and reach. null with number == Count: there is none.
		// null with a lower number: the tick's cell budget is spent. Reserved places are skipped without a map check.
		public static CPos? PickSpot(World world, RepairRect around, CPos home, Actor unit, Func<CPos, bool> isReserved,
			RepairTickBudget budget, ref int number)
		{
			var mobile = unit.TraitOrDefault<Mobile>();
			if (mobile == null)
			{
				number = RepairWaitSpot.Count;
				return null;
			}

			for (; number < RepairWaitSpot.Count; number++)
			{
				var (x, y) = RepairWaitSpot.CellAt(around, home.X, home.Y, number);
				var cell = new CPos(x, y);
				if (isReserved(cell) || !world.Map.Contains(cell))
					continue;

				if (!budget.Take(world.WorldTick))
					return null;

				if (mobile.CanStayInCell(cell) && mobile.CanEnterCell(cell, unit)
					&& mobile.PathFinder.PathMightExistForLocomotorBlockedByImmovable(mobile.Locomotor, unit.Location, cell))
				{
					number++;
					return cell;
				}
			}

			return null;
		}
	}
}
