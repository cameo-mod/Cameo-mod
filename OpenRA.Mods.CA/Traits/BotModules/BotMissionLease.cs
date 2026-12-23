#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
#pragma warning disable CS0618 // L2: this seam is the one named caller of the legacy lease members (its row-off branches)
	/// <summary>
	/// UBA-LEASE-MIGRATE slice 1 (row lease_mission_callers): the two callers of the exact lease verbs, so a migrated module says what it means.
	/// Retain (no registry call) and acquire/transfer (a fresh token) are not here: a module that only keeps its lease running calls nothing, and a unit
	/// that is free or held for another purpose is claimed with TryClaim as before.
	/// With the row off (<see cref="IBotUnitLeases.MissionCallers"/> false) both calls ARE the old TryClaim, so nothing changes.
	/// </summary>
	public static class BotMissionLease
	{
		/// <summary>
		/// A NEW MISSION for a unit the owner already holds for this purpose (an MCV sent to another site, a harvester sent to another field, a unit that
		/// moved to another squad): the token stays, the revision goes up, so an order queued for the old mission is refused at the gate. A unit the owner does not
		/// hold yet is claimed as before (a fresh lease starts at revision 0, and nothing was stamped for it). A refused claim is false, as TryClaim; so is a refused
		/// BeginMission on a held lease (the caller must not act as if the mission changed).
		/// </summary>
		public static bool Begin(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose, int durationTicks)
		{
			if (leases == null)
				return true;

			// STRICT: a held lease with the row on has exactly one answer, the one BeginMission gives. A refused begin must NOT fall back to TryClaim: that
			// would renew the old mission without a new revision, report success, and leave the old mission's queued orders valid.
			if (leases.MissionCallers && Held(leases, actor, owner, purpose) is BotLease held)
				return leases.BeginMission(actor, owner, held.Token, durationTicks, out _);

			return leases.TryClaim(actor, owner, purpose, durationTicks);
		}

		/// <summary>
		/// A PLAIN RENEWAL (heartbeat) of the lease the owner holds: the token and the revision stay, queued orders stay valid, and a unit that is out of the world
		/// (cargo) keeps its lease. When the exact renewal is refused, or the unit is not held yet, it falls back to TryClaim, so the result is never worse than before.
		/// </summary>
		public static bool Renew(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose, int durationTicks)
		{
			if (leases == null)
				return true;

			if (leases.MissionCallers && Held(leases, actor, owner, purpose) is BotLease held && leases.TryRenewExpected(actor, owner, held.Token, purpose, durationTicks))
				return true;

			return leases.TryClaim(actor, owner, purpose, durationTicks);
		}

		/// <summary>
		/// ENDS the lease a module holds for ONE purpose (a squad dismissed, a unit returned to the pool, a plan rolled back). With the row on only the lease the owner holds for
		/// `purpose` is released, by its current token (the exact release); a lease the owner holds for another purpose, or that someone else holds, is left alone, which the legacy
		/// owner-only Release did not guarantee. A unit that holds no live lease needs nothing (the prune drops an expired entry). Off = the legacy Release exactly as before.
		/// </summary>
		public static void End(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose)
		{
			if (leases == null)
				return;

			if (leases.ScopedParting(actor, owner))
			{
				leases.ReleaseExpected(actor, owner, 0, -1);
				return;
			}

			if (!leases.MissionCallers)
			{
				leases.Release(actor, owner);
				return;
			}

			if (Held(leases, actor, owner, purpose) is BotLease held)
				leases.Release(actor, owner, held.Token);
		}

		/// <summary>
		/// CONSOLIDATE-FINISH slice R (row lease_exact_releases; design 525eef96): the release of a module that claims with ONE purpose. Row off
		/// (<see cref="IBotUnitLeases.ExactReleases"/> false) = the legacy owner-only Release, exactly as before. Row on = only the live lease the owner holds for `purpose`
		/// is released, by its current token: a late or repeated release cannot drop a lease the owner holds for another purpose. A live lease of this owner for ANOTHER
		/// purpose is left alone and reported as a miss (a call-site bug). No live lease of this owner (free, expired, gone, someone else's, or token 0 after the counter
		/// ran out) = nothing to do, not a miss: the prune or the expiry ends it. Reads only its own row, never <see cref="IBotUnitLeases.MissionCallers"/>.
		/// LIMIT (Code Monkey review 83c56eca, finding 1): a re-claim for the SAME purpose is a renewal, one lease with one token, so a late release after the owner took
		/// the unit for a new job of the same purpose ends that lease, exactly as the legacy Release did. A module that can hold two records for one unit must release
		/// only when the last record ends, or keep the token it was given at the claim.
		/// </summary>
		public static void EndExact(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose)
		{
			if (leases == null)
				return;

			if (leases.ScopedParting(actor, owner))
			{
				leases.ReleaseExpected(actor, owner, 0, -1);
				return;
			}

			if (!leases.ExactReleases)
			{
				leases.Release(actor, owner);
				return;
			}

			if (leases.LeaseOf(actor) is not BotLease held || held.Owner != owner || held.Token == 0)
				return;

			if (held.Purpose == purpose)
				leases.Release(actor, owner, held.Token);
			else
				leases.NoteExactReleaseMiss(actor, owner, purpose, held.Purpose);
		}

		/// <summary>
		/// CONSOLIDATE-FINISH slice R (row lease_exact_releases): the release of a module that claims with MORE than one purpose (the engineer: Capture or Engineer by job).
		/// Row off = the legacy owner-only Release. Row on = the live lease this owner holds on the unit, whatever its purpose, released by its current token.
		/// It gives NO late-release protection: it cannot tell an old job from a new one and ends whatever this owner holds now (the same effect as the legacy Release,
		/// minus the legacy call). Use it only where the release runs in the same step that drops the module's one record of the unit.
		/// </summary>
		public static void EndHeld(IBotUnitLeases leases, Actor actor, string owner)
		{
			if (leases == null)
				return;

			if (leases.ScopedParting(actor, owner))
			{
				leases.ReleaseExpected(actor, owner, 0, -1);
				return;
			}

			if (!leases.ExactReleases)
			{
				leases.Release(actor, owner);
				return;
			}

			if (leases.LeaseOf(actor) is BotLease held && held.Owner == owner && held.Token != 0)
				leases.Release(actor, owner, held.Token);
		}

		/// <summary>
		/// CONSOLIDATE-FINISH slice S1 (SQUAD-END-HELD, row lease_exact_releases; design faf5c14b + delta fc16ddd1): the release of a module that has just given a unit up and
		/// must hold NO lease on it afterwards, whatever the purpose (the squad manager: Squad, or Emergency while the order gate's takeover has not met a heartbeat yet).
		/// Row on = <see cref="EndHeld"/>. Row off = <see cref="End"/> for `legacyPurpose`, exactly as these call sites did before (they read the mission-callers row, so the
		/// exact-releases row must not change them when it is off).
		/// </summary>
		public static void EndOwned(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose legacyPurpose)
		{
			if (leases == null)
				return;

			if (leases.ExactReleases)
				EndHeld(leases, actor, owner);
			else
				End(leases, actor, owner, legacyPurpose);
		}

		/// <summary>
		/// M2-e E1 (M2E_LANES_IDLE_TRISTATE_DESIGN_01 section 1): applies a heartbeat's eligibility verdict to the lease the module holds under the captured `token`.
		/// Qualified renews that exact lease (the token and the revision stay); Deferred changes nothing and never releases (a valid claim is kept, no legacy fallback);
		/// Invalid ends exactly that lease with the captured token (a lease that is no longer this one is left alone). Returns true while the lease is still the
		/// module's (Qualified renewed, or Deferred kept) and false once it is gone or was refused. No service (classic) = no contract: only Invalid reports false.
		/// </summary>
		public static bool Settle(IBotUnitLeases leases, Actor actor, string owner, long token, BotLeasePurpose purpose, int durationTicks, BotQualify verdict)
		{
			switch (verdict)
			{
				case BotQualify.Qualified:
					return leases == null || leases.TryRenewExpected(actor, owner, token, purpose, durationTicks);

				case BotQualify.Deferred:
					return true;

				default:
					if (leases != null && token != 0)
						leases.Release(actor, owner, token);

					return false;
			}
		}

		/// <summary>
		/// M2-e K3 (design 02): a Deferred verdict keeps a claim only up to `bound` consecutive heartbeats, else it becomes Invalid (the lease ends exactly, never parks).
		/// `deferredBeats` is one counter per (reader, actor): a Deferred beat counts, Qualified and Invalid reset it. The bound-th Deferred beat is the last one kept;
		/// bound 0 keeps none. Pure.
		/// </summary>
		public static BotQualify BoundDeferred(BotQualify verdict, ref int deferredBeats, int bound)
		{
			if (verdict != BotQualify.Deferred)
			{
				deferredBeats = 0;
				return verdict;
			}

			deferredBeats++;
			if (deferredBeats <= bound)
				return BotQualify.Deferred;

			deferredBeats = 0;
			return BotQualify.Invalid;
		}

		/// <summary>S1: whether a unit that leaves a squad is released even when the module's own claimed set does not name it yet (row on only; row off = the old gate).</summary>
		public static bool ReleasesUnlisted(IBotUnitLeases leases) => leases != null && leases.ExactReleases;

		/// <summary>UBA-SPEC-01 L3-P: the parting helper. The six parting sites use it when the registry switch PartingOrderHelper is on; no registry (classic) = the inline statements.</summary>
		public static bool PartingHelperOn(IBotUnitLeases leases) => leases != null && leases.PartingOrderHelperOn;

		/// <summary>UBA-SPEC-01 L3-P: the order (when there is one) is queued first, while the lease is still held, then the unit is released: by owner (EndHeld), or by exact purpose (EndExact) when one is given. The same orders and releases as the inline statements it replaces.</summary>
		public static void OrderThenRelease(Action<Order> queue, IBotUnitLeases leases, Actor actor, string owner, Order order, BotLeasePurpose? exact)
		{
			if (order != null)
				queue(order);

			if (exact is BotLeasePurpose purpose)
				EndExact(leases, actor, owner, purpose);
			else
				EndHeld(leases, actor, owner);
		}

		/// <summary>M2-c: queue a parting order, then renew the owner's lease for its bounded drain window.</summary>
		public static void OrderThenPart(Action<Order> queue, IBotUnitLeases leases, Actor actor, string owner, Order order, BotLeasePurpose purpose, int ticks)
		{
			if (order != null)
				queue(order);

			if (!BotUnitLeases.TryClaim(leases, actor, owner, purpose, ticks))
				EndHeld(leases, actor, owner);
		}

		/// <summary>
		/// CONSOLIDATE-FINISH slice R6 (EXACT-TRANSFER, row lease_exact_releases; design faf5c14b section 2 as ruled by the Leader 12-09): a module takes a unit for a ride
		/// that another module holds for a capture job. Row off = the legacy unconditional Transfer (it takes the unit from ANY holder), exactly as before.
		/// Row on: a free unit is claimed; a unit this owner already holds is re-claimed; a unit held for Capture is handed over with the expected-owner, expected-token
		/// transfer, so a lease that changed since it was read is not overwritten; a unit held by another module for anything else is REFUSED.
		/// "Held for Capture" is any module's Capture lease (the capture manager or the engineer module): the ride exists to carry them.
		/// The caller frees what it took when a later unit of the same run is refused (no hand-back: the previous holder re-takes on its next scan).
		/// </summary>
		public static bool TakeFromCapture(IBotUnitLeases leases, Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks)
		{
			if (leases == null)
				return true;

			if (!leases.ExactReleases)
				return leases.Transfer(actor, newOwner, purpose, durationTicks);

			if (leases.LeaseOf(actor) is not BotLease held || held.Owner == newOwner)
				return leases.TryClaim(actor, newOwner, purpose, durationTicks);

			if (held.Purpose != BotLeasePurpose.Capture)
				return false;

			return leases.TransferLease(actor, held.Owner, held.Token, newOwner, purpose, durationTicks) > 0;
		}

		static BotLease? Held(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose) =>
			leases.LeaseOf(actor) is BotLease l && l.Owner == owner && l.Purpose == purpose && l.Token != 0 ? l : null;
	}
#pragma warning restore CS0618
}
