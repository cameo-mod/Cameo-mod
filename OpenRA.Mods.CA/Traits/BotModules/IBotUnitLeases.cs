#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Why a module holds a unit (LC1, AI_MASTER_PLAN §3). Logged, and read by the ownership watchdog (LC5).</summary>
	public enum BotLeasePurpose { Squad, Scout, Beacon, Capture, Engineer, Crate, McvExpansion, Mission, Emergency, Repair, Garrison, Harvest }

	/// <summary>One module's claim on one unit. `ExpiresTick` is the failsafe: a holder that stops renewing loses it.</summary>
	/// <summary>
	/// `Serial` is the lease's identity: the table hands out a new one for every new claim (a reclaim in the same tick included) and keeps
	/// it through a same-owner renewal. Consumers that must tell two leases apart compare serials, never the tick.
	/// UBA-CORE-01: `Generation` is the lease's token (0 = unversioned, never issued). A new lease, a preempt, a transfer and a
	/// change of purpose each get a fresh generation from a per-registry counter that never repeats; a renewal by the same
	/// owner for the same purpose keeps it. A holder that keeps the token can later prove which lease it means.
	/// </summary>
	public readonly record struct BotLease(string Owner, BotLeasePurpose Purpose, int AcquiredTick, int ExpiresTick, long Serial = 0, int Generation = 0);

	/// <summary>How a lease ended (one outcome per lease generation).</summary>
	public enum BotLeaseEndReason { Released, Expired, Gone, Preempted, Transferred }

	/// <summary>UBA-CORE-01: the one terminal record of a lease, attributed to its owner and generation. Observation only.</summary>
	public readonly record struct BotLeaseEnd<TKey>(TKey Key, string Owner, int Generation, BotLeaseEndReason Reason, int Tick);

	/// <summary>
	/// LC1: the common unit-claim contract (docs/design/AI_REVIEW_FRANSOTTO_2026-09-30.md, review P0 — "Actor.IsIdle is
	/// not an ownership primitive"). A module that sends a unit on a long-lived job claims it first and skips units
	/// another module holds; holders either release, or renew every evaluation (a heartbeat) and let the lease expire
	/// when they drop the unit. Not a scheduler: modules keep their own logic and only ask "may I?".
	/// </summary>
	public interface IBotUnitLeases
	{
		/// <summary>Claim or re-claim for `durationTicks` (≤ 0 = until released). False when another owner holds it.</summary>
		bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks);

		/// <summary>End this owner's lease (a no-op when someone else holds it).</summary>
		void Release(Actor actor, string owner);

		/// <summary>True when an unexpired lease of a DIFFERENT owner covers the unit.</summary>
		bool IsClaimedByOther(Actor actor, string owner);

		BotLease? LeaseOf(Actor actor);

		/// <summary>
		/// DESIGN §19.6 (maintainer 2026-09-30): an emergency takes a claimed unit over. The holder loses the lease and is
		/// told through <see cref="IBotUnitLeaseLost"/>; false when the unit is gone.
		/// </summary>
		bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks);

		/// <summary>
		/// The negotiated handoff: atomically re-keys the unit's lease to `newOwner`, whoever currently holds it — one
		/// module passing a unit to another it agreed to work with (e.g. an engineer run's passengers going to the
		/// transport provider for the ride, so §19.6's order gate counts the rider orders as owned). Cooperation, not
		/// an emergency: no <see cref="IBotUnitLeaseLost"/> fires and the takeover is not counted as a preempt.
		/// False when the unit is gone.
		/// </summary>
		bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks);

		// UBA-CORE-01 (switch LeaseGenerationTokens). FOUNDATION ONLY: no live caller passes a generation yet (UBA-MCV-01 and
		// UBA-SQUAD-01 S3 are the first), so with the switch ON a game behaves exactly as with it OFF until they do.
		// The members below have default bodies, so an implementer without
		// tokens (a test double, classic) is unchanged: it reports generation 0/1, admits every order and releases as before.

		/// <summary>Like <see cref="TryClaim(Actor,string,BotLeasePurpose,int)"/>, and reports the lease's generation (0 when refused or unversioned).</summary>
		bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out int generation)
		{
			generation = 0;
			return TryClaim(actor, owner, purpose, durationTicks);
		}

		/// <summary>
		/// End this owner's lease only if it is still the lease the caller means: with tokens on, a stale generation (the unit
		/// was handed on or re-claimed since) leaves the current lease in place and returns false. Generation 0 = legacy release.
		/// </summary>
		bool Release(Actor actor, string owner, int generation)
		{
			Release(actor, owner);
			return true;
		}

		/// <summary>
		/// <see cref="Transfer(Actor,string,BotLeasePurpose,int)"/> that returns the NEW generation (> 0), or 0 when the unit is gone.
		/// An implementer without tokens reports 1 on success.
		/// </summary>
		int TransferLease(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			Transfer(actor, newOwner, purpose, durationTicks) ? 1 : 0;

		/// <summary>
		/// Order admission, asked BEFORE an order is queued: false when with tokens on `owner` no longer holds the unit
		/// under `generation` (a delayed order of the old owner after a handoff). Generation 0 = the caller carries no token
		/// (admitted, the type-scoped order gate still applies); no lease on the unit = admitted. Never mutates anything.
		/// </summary>
		bool Admits(Actor actor, string owner, int generation) => true;
	}

	/// <summary>
	/// Implemented by a lease holder that wants to hear when an emergency took its unit (DESIGN §19.6). Matched by owner
	/// name: the registry notifies the Player traits whose type name is the old lease owner (the `nameof(...)` convention
	/// every holder uses). A holder without it learns on its next heartbeat, when its re-claim is denied.
	/// </summary>
	public interface IBotUnitLeaseLost
	{
		void LeaseLost(Actor actor, string newOwner, BotLeasePurpose purpose);
	}

	public static class BotUnitLeases
	{
		/// <summary>
		/// The player's enabled lease service, or null. Resolved at every use, never cached: the registry is conditional
		/// (genericbot), and a cache taken before the condition lands stays null for the match (LC4's bug class).
		/// Null means "no contract": callers behave exactly as before, which keeps `classic` untouched.
		/// </summary>
		public static IBotUnitLeases Of(Player player) =>
			player?.PlayerActor.TraitsImplementing<IBotUnitLeases>().FirstOrDefault(l => l.IsTraitEnabled());

		/// <summary>Claim through a possibly-absent service: without one, every claim succeeds (the old behaviour).</summary>
		public static bool TryClaim(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) =>
			leases == null || leases.TryClaim(actor, owner, purpose, durationTicks);

		/// <summary>Claim that also reports the generation. Without a service every claim succeeds and the generation is 0 (unversioned).</summary>
		public static bool TryClaim(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out int generation)
		{
			generation = 0;
			return leases == null || leases.TryClaim(actor, owner, purpose, durationTicks, out generation);
		}

		/// <summary>Release by generation through a possibly-absent service: without one it "succeeds" (nothing is held).</summary>
		public static bool Release(IBotUnitLeases leases, Actor actor, string owner, int generation) =>
			leases == null || leases.Release(actor, owner, generation);

		/// <summary>Transfer that returns the new generation. Without a service the transfer "succeeds" and reports 1, the same value an implementer without tokens reports; 0 = the unit is gone.</summary>
		public static int TransferLease(IBotUnitLeases leases, Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			leases == null ? 1 : leases.TransferLease(actor, newOwner, purpose, durationTicks);

		/// <summary>Order admission through a possibly-absent service: without one every order is admitted (the old behaviour).</summary>
		public static bool Admits(IBotUnitLeases leases, Actor actor, string owner, int generation) =>
			leases == null || leases.Admits(actor, owner, generation);

		public static bool IsClaimedByOther(IBotUnitLeases leases, Actor actor, string owner) =>
			leases != null && leases.IsClaimedByOther(actor, owner);

		/// <summary>Hand off through a possibly-absent service: without one, the transfer "succeeds" (the old behaviour).</summary>
		public static bool Transfer(IBotUnitLeases leases, Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			leases == null || leases.Transfer(actor, newOwner, purpose, durationTicks);
	}
}
