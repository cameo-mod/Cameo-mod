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

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("M2-e E2 (row idle_pool_lease; read only while the registry's IdlePoolLease is on): how many heartbeats a pooled unit that is out of the world (loaded in a transport, in a hangar) keeps its Idle claim " +
			"before the pool lets it go (K3). The unit is taken back by FindNewUnits once it is back in the world. 0 = never kept.")]
		public readonly int IdleDeferredBound = 3;
	}

	/// <summary>
	/// M2-e E2b (M2E_LANES_IDLE_TRISTATE_DESIGN_02 section 2, with the design author's ruling: "design 02 section 2.2 door replaced by read-side PoolLeaseOk").
	/// The idle pool holds a lease (purpose Idle) per pooled unit while the registry's IdlePoolLease is on. The Idle lease yields to every claim by another owner,
	/// so the pool never blocks a module; the squad manager must instead never TAKE a pool unit another module holds. That is the read side: PoolLeaseOk is the only
	/// way an ordering or drafting read accepts a pool unit, and the heartbeat (PoolReap) adopts every unleased pool unit, renews the Idle claim, and drops the units
	/// another owner holds. With the registry switch off (or no registry) every member here is the old `!IsClaimedByOther` check or a no-op.
	/// </summary>
	public partial class SquadManagerBotModuleCA : IBotUnitLeaseLost
	{
		// K3: one deferred-beat counter per pooled actor that is out of the world.
		readonly Dictionary<Actor, int> idleDeferredBeats = new();

		// K2: a notice can arrive late (a gated bot's notice waits for its slot), so the handler only COUNTS it (DEV evidence, never read by the logic): the next heartbeat's
		// drop is decided by the lease the unit holds THEN. Never applied inside a draft loop.
		internal int IdleLostNotices;

		static bool IdlePoolOn(IBotUnitLeases leases) => leases != null && leases.IdlePoolLeaseOn;

		int IdleLeaseTicks() => LeaseHeartbeatTicks() * 3;

		/// <summary>The one read-side check of a pool unit. Off: exactly `!IsClaimedByOther`. On: not held by another owner, and the squad manager holds a lease on it (an Idle claim is taken when there is none). Has a claim side effect: call it only where the unit may be ordered or drafted, never from a counting-only read.</summary>
		internal bool PoolLeaseOk(IBotUnitLeases leases, Actor actor)
		{
			if (BotUnitLeases.IsClaimedByOther(leases, actor, LeaseOwner))
				return false;

			return !IdlePoolOn(leases) || AdoptIdle(leases, actor);
		}

		/// <summary>True while the squad manager holds the unit: its own lease of any purpose is left alone (a Squad lease is never downgraded), a free unit gets an Idle claim.</summary>
		bool AdoptIdle(IBotUnitLeases leases, Actor actor)
		{
			if (leases.LeaseOf(actor) is BotLease held && held.Owner == LeaseOwner && held.Purpose != BotLeasePurpose.Idle)
				return true;

			return leases.TryClaim(actor, LeaseOwner, BotLeasePurpose.Idle, IdleLeaseTicks());
		}

		/// <summary>TeamLeadJoinable has no lease check of its own today; with the pool lease on it asks PoolLeaseOk like the other pool reads. Off: true, the old predicate unchanged.</summary>
		bool PoolLeaseOkWhenOn(Actor actor)
		{
			var leases = BotUnitLeases.Of(Player);
			return !IdlePoolOn(leases) || PoolLeaseOk(leases, actor);
		}

		/// <summary>The counting-only twin of the lease-checked read above: with the pool lease on the unit is counted when no other owner holds it, and NO claim is taken. Off: true, the old predicate unchanged.</summary>
		bool PoolLeaseFreeWhenOn(Actor actor)
		{
			var leases = BotUnitLeases.Of(Player);
			return !IdlePoolOn(leases) || !BotUnitLeases.IsClaimedByOther(leases, actor, LeaseOwner);
		}

		/// <summary>K2 (IBotUnitLeaseLost): another module claimed a unit this module held. The handler branches on membership: a pool unit is counted (the heartbeat drops it); a squad unit is
		/// left to the squad heartbeat; anything else is not ours to act on. Same-owner moves (pool to squad) never fire this notice.</summary>
		public void LeaseLost(Actor actor, string newOwner, BotLeasePurpose purpose)
		{
			if (actor == null || !IdlePoolOn(BotUnitLeases.Of(Player)))
				return;

			foreach (var p in unitsHangingAroundTheBase)
				if (p.Actor == actor)
				{
					IdleLostNotices++;
					return;
				}
		}

		/// <summary>
		/// The pool half of the lease heartbeat (ReconcileSquadLeasesCore) and of the attack-force take. Off: the old pass (drop what another module holds). On: the same drop, plus
		/// the lost-notice queue judged against the lease held now, the Idle adoption and renewal, and the K3 bound for units that are out of the world.
		/// </summary>
		void PoolReap(IBotUnitLeases leases)
		{
			if (leases == null)
				return;

			if (!leases.IdlePoolLeaseOn)
			{
				unitsHangingAroundTheBase.RemoveAll(u =>
				{
					if (u.Actor == null || !BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner))
						return false;

					LedgerHeartbeat("pool_claimed_by_other", u.Actor);
					DutyMapRelease(u.Actor);
					activeUnits.Remove(u.Actor);
					return true;
				});
				return;
			}

			// A late notice names a unit that may have been re-taken since (drafted into a squad, claimed back): only the lease held now decides, and the drop below
			// covers a unit another owner holds.
			var ticks = IdleLeaseTicks();
			var bound = Math.Max(0, Info.IdleDeferredBound);
			unitsHangingAroundTheBase.RemoveAll(u =>
			{
				var a = u.Actor;
				if (a == null)
					return false;

				if (BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))
					return DropPoolUnit(a, "pool_claimed_by_other");

				// A dead unit keeps the old path (the pool is cleaned where it always was); its lease ends as Gone on its own.
				if (a.IsDead)
					return false;

				idleDeferredBeats.TryGetValue(a, out var beats);
				var verdict = BotMissionLease.BoundDeferred(a.IsInWorld ? BotQualify.Qualified : BotQualify.Deferred, ref beats, bound);
				if (beats == 0)
					idleDeferredBeats.Remove(a);
				else
					idleDeferredBeats[a] = beats;

				switch (verdict)
				{
					case BotQualify.Deferred:
						return false;
					case BotQualify.Invalid:
						if (leases.LeaseOf(a) is BotLease idle && idle.Owner == LeaseOwner && idle.Purpose == BotLeasePurpose.Idle)
							BotMissionLease.EndOwned(leases, a, LeaseOwner, BotLeasePurpose.Idle);
						return DropPoolUnit(a, "idle_deferred_bound");
					default:
						// A refused adoption leaves the pool and activeUnits, so the next FindNewUnits picks the unit up again.
						return AdoptIdle(leases, a) ? false : DropPoolUnit(a, "idle_adopt_refused");
				}
			});

			if (idleDeferredBeats.Count > 0)
				foreach (var a in idleDeferredBeats.Keys.ToArray())
					if (a.IsDead || !unitsHangingAroundTheBase.Any(p => p.Actor == a))
						idleDeferredBeats.Remove(a);
		}

		bool DropPoolUnit(Actor a, string why)
		{
			LedgerHeartbeat(why, a);
			DutyMapRelease(a);
			activeUnits.Remove(a);
			idleDeferredBeats.Remove(a);
			return true;
		}
	}
}
