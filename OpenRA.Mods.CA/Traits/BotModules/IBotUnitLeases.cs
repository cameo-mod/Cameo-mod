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
using System.Linq;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Why a module holds a unit (LC1, AI_MASTER_PLAN §3). Logged, and read by the ownership watchdog (LC5).</summary>
	/// <remarks>`Idle` (M2-e E2) is the squad manager's pool holder: it yields to ANY claim by another owner (BotLeaseTable.TryClaim) and is never a claim against anyone else (IsClaimedByOther). It is appended last so every existing value keeps its number.</remarks>
	public enum BotLeasePurpose { Squad, Scout, Beacon, Capture, Engineer, Crate, McvExpansion, Mission, Emergency, Repair, Garrison, Harvest, Idle }

	public enum PartingReleaseResult { Released, NoLease, Refused }

	/// <summary>
	/// M2-e E1 (M2E_LANES_IDLE_TRISTATE_DESIGN_01 section 1; UBA_IMPL_PLAN_14 :84): a heartbeat's eligibility verdict for a unit a module already holds.
	/// Qualified = still eligible: renew. Deferred = cannot be read now (out of the world, an invisible target): keep a valid claim, never release it and never fall
	/// back to the legacy path. Invalid = no longer eligible: end the lease exactly with the captured token. This is the verdict, not the order outcome
	/// (BotLeaseOutcome and BotOrderOutcome keep their names).
	/// </summary>
	public enum BotQualify { Qualified, Deferred, Invalid }

	/// <summary>One module's claim on one unit. `ExpiresTick` is the failsafe: a holder that stops renewing loses it.</summary>
	/// <summary>
	/// UBA-CORE-01b: `Token` is the lease's ONE identity (0 = unversioned, never issued), a monotonic 64-bit counter per registry that
	/// never repeats. A new lease (a reclaim in the same tick included), a preempt, a transfer and a change of purpose each get a
	/// fresh token; a renewal by the same owner for the same purpose keeps it. Telemetry tallies (`Serial`) and release/admission
	/// guards (`Generation`) are the same number, so they can never disagree about whether two leases are the same lease.
	/// A holder that keeps the token can later prove which lease it means.
	/// UBA-CORE-02-STALE: `Revision` counts the missions an owner began under ONE lease. A same-owner, same-purpose TryClaim is a renewal (token and
	/// revision kept), so the token alone cannot tell "the same mission, renewed" from "a new mission for the same purpose"; <see cref="IBotUnitLeases.BeginMission"/>
	/// bumps the revision and keeps the token. A new lease starts at revision 0. A queued order that carries (token, revision) is stale when either moved.
	/// </summary>
	public readonly record struct BotLease(string Owner, BotLeasePurpose Purpose, int AcquiredTick, int ExpiresTick, long Token = 0, int Revision = 0)
	{
		/// <summary>The lease identity telemetry compares (same value as <see cref="Token"/>).</summary>
		public long Serial => Token;

		/// <summary>The guard token of release and admission (same value as <see cref="Token"/>).</summary>
		public long Generation => Token;
	}

	/// <summary>How a lease ended (one outcome per lease token).</summary>
	public enum BotLeaseEndReason { Released, Expired, Gone, Preempted, Transferred, Taken }

	/// <summary>UBA-CORE-01: the one terminal record of a lease, attributed to its owner and token. Observation only.</summary>
	public readonly record struct BotLeaseEnd<TKey>(TKey Key, string Owner, long Generation, BotLeaseEndReason Reason, int Tick);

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
		[Obsolete(LegacyLeaseCall.Message)]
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
		[Obsolete(LegacyLeaseCall.Message)]
		bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks);

		// UBA-CORE-01 / 01b (switch LeaseGenerationTokens). The members below have default bodies, so an implementer without
		// tokens (a test double, classic) is unchanged: it reports token 0/1, admits every order and releases as before.
		// SCOPE, stated plainly (R_LEASE_MERGE_01): the TOKEN-REQUIRED members (Release with a token, TransferLease with an expected
		// owner + token) are the guarded paths. The plain `Release(actor, owner)` and `Transfer(...)` above stay as the LEGACY paths:
		// they ignore tokens in every mode (about 35 call sites in 15 modules still use them), so stale-release safety is end to end
		// only for a consumer that carries its token. Migrating the holders lane by lane is UBA-LEASE-MIGRATE; do not claim more.

		/// <summary>Like <see cref="TryClaim(Actor,string,BotLeasePurpose,int)"/>, and reports the lease's token (0 when refused or unversioned).</summary>
		bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out long token)
		{
			token = 0;
			return TryClaim(actor, owner, purpose, durationTicks);
		}

		/// <summary>
		/// TOKEN-REQUIRED release: ends this owner's lease only if it is still the lease the caller means. With tokens enforced a
		/// token that is not the current one, and token 0 (no token), leaves the lease in place and returns false. With tokens
		/// off the token is ignored (the switch-off behaviour is the legacy one).
		/// </summary>
		bool Release(Actor actor, string owner, long token)
		{
#pragma warning disable CS0618 // L2: the fallback of an implementer without tokens
			Release(actor, owner);
#pragma warning restore CS0618
			return true;
		}

		/// <summary>
		/// LEGACY unconditional <see cref="Transfer(Actor,string,BotLeasePurpose,int)"/> that returns the NEW token (> 0), or 0 when
		/// the unit is gone. An implementer without tokens reports 1 on success. Prefer the expected-owner overload.
		/// </summary>
#pragma warning disable CS0618 // L2: the two fallbacks of an implementer without tokens
		long TransferLease(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			Transfer(actor, newOwner, purpose, durationTicks) ? 1 : 0;

		/// <summary>
		/// TOKEN-REQUIRED transfer: re-keys the lease to `newOwner` only while the current lease is still `expectedOwner`'s under
		/// `expectedToken` (a delayed handoff request of an old holder cannot overwrite a newer lease). Returns the NEW token (> 0),
		/// or 0 when refused or the unit is gone. With tokens enforced a token of 0 is refused; with tokens off only the owner is
		/// compared. A free or expired key is refused: a transfer hands over a lease, it does not create one.
		/// </summary>
		long TransferLease(Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			LeaseOf(actor) is BotLease held && held.Owner == expectedOwner && Transfer(actor, newOwner, purpose, durationTicks) ? 1 : 0;
#pragma warning restore CS0618

		/// <summary>
		/// Order admission, asked BEFORE an order is queued: false when with tokens on `owner` no longer holds the unit
		/// under `token` (a delayed order of the old owner after a handoff). Token 0 = the caller carries no token
		/// (admitted, the type-scoped order gate still applies); no lease on the unit = admitted. Never mutates anything.
		/// </summary>
		bool Admits(Actor actor, string owner, long token) => true;

		// UBA-CORE-02-STALE. Four distinct verbs, never mixed (design: retain / renew / transfer / acquire):
		//   RETAIN   = no registry call; the lease is left to run and may expire (module logic only).
		//   RENEW    = TryClaim (same owner, same purpose: token and revision kept, expiry moves) or TryRenewExpected (the same, and only for the lease the caller means).
		//   NEW MISSION under the same lease = BeginMission (token kept, revision + 1, expiry moves): queued orders of the old mission become stale.
		//   TRANSFER / ACQUIRE = TransferLease, TryClaim of a free unit, a changed purpose, a preempt: a fresh token.

		/// <summary>
		/// RENEW only the lease the caller means: succeeds when `owner` still holds the unit for `purpose` under `expectedToken` (token 0 never matches),
		/// and keeps token, revision and acquired tick while the expiry moves. A free, expired, foreign, re-purposed or re-leased unit is refused and nothing changes.
		/// Works for a unit that is out of the world (cargo in a transport keeps its lease). An implementer without tokens renews like TryClaim.
		/// </summary>
		bool TryRenewExpected(Actor actor, string owner, long expectedToken, BotLeasePurpose purpose, int durationTicks) =>
			TryClaim(actor, owner, purpose, durationTicks);

		/// <summary>
		/// BEGIN A NEW MISSION under the lease `owner` holds with `expectedToken`: the token is kept (releases and transfers by that token still work),
		/// the revision goes up by one and is reported, the expiry moves. Orders that were queued under the old revision are refused when they reach the
		/// order gate. False (nothing changed) for a free, expired, foreign or re-leased unit, or token 0. An implementer without tokens reports revision 0.
		/// </summary>
		bool BeginMission(Actor actor, string owner, long expectedToken, int durationTicks, out int revision)
		{
			revision = 0;
			return LeaseOf(actor) is BotLease held && held.Owner == owner;
		}

		/// <summary>
		/// UBA-LEASE-MIGRATE (row lease_mission_callers): true when the migrated callers should use the exact verbs (<see cref="BotMissionLease"/>): BeginMission on a mission replacement, TryRenewExpected on a plain renewal.
		/// False (the default, and every implementer without the row) = the callers use TryClaim exactly as before.
		/// </summary>
		bool MissionCallers => false;

		/// <summary>
		/// CONSOLIDATE-FINISH slice R (row lease_exact_releases): true when the modules that end a lease through <see cref="BotMissionLease.EndExact"/> or
		/// <see cref="BotMissionLease.EndHeld"/> release it by its current token. False (the default, and every implementer without the row) = the legacy owner-only Release.
		/// </summary>
		bool ExactReleases => false;

		/// <summary>
		/// CONSOLIDATE-FINISH slice R: an exact release found the owner's live lease on the unit, but for another purpose than the one named, so nothing was released.
		/// Counted by the registry (a non-zero count is a call-site bug). The default does nothing.
		/// </summary>
		void NoteExactReleaseMiss(Actor actor, string owner, BotLeasePurpose asked, BotLeasePurpose held) { }

		/// <summary>
		/// CONSOLIDATE-FINISH L1: true when the order gate is strict for this issuer's lane (the module is listed as migrated), so an order it issues for a
		/// unit with no live lease is refused. False (the default, and every implementer without migrated lanes) = today's behaviour.
		/// </summary>
		bool IsMigratedLane(string issuer) => false;

		// UBA-SPEC-01 L3-P: the registry switch PartingOrderHelper (default off; the registry overrides it).
		bool PartingOrderHelperOn => false;
		bool TransportPartingLeaseOn => false;

		// Old providers cannot prove the identity of a mission.
		bool ScopedParting(Actor actor, string owner) => false;
		PartingReleaseResult ReleaseExpected(Actor actor, string owner, long token, int revision) => PartingReleaseResult.Refused;

		bool TryClaimParting(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out BotLease issued)
		{
			issued = default;
			return false;
		}

		/// <summary>M2-e E2 (row idle_pool_lease): true when the squad manager's idle pool holds a lease for each pooled unit (purpose Idle, yields to every claim). False (the default) = the pool is unleased as before.</summary>
		bool IdlePoolLeaseOn => false;

		/// <summary>
		/// M2-d (registry switch McvSingleIssuer, default off): only the MCV expansion manager may order an MCV. The order gate and the expansion planner read
		/// this one member. False (the default, and every implementer without the switch) = today's behaviour.
		/// </summary>
		bool McvSingleIssuerOn => false;

		/// <summary>M2-d: true when `info` is an MCV type of this player's expansion manager(s). False by default (no registry, a test double).</summary>
		bool IsMcvType(ActorInfo info) => false;
	}

	/// <summary>
	/// CONSOLIDATE-FINISH L1 (CONSOLIDATE_FINISH_L1_INTERLOCK_DESIGN_01 + DELTA_01): whether a module must claim the unit's lease before it orders it.
	/// A migrated lane always claims: its DEV ablation row cannot switch the claim off, because the strict gate would then refuse every order of the lane.
	/// Pure; the caller reads the registry only when the switch is on and the row is ablated (it passes false otherwise).
	/// </summary>
	public static class LaneClaim
	{
		public static bool MustClaim(bool switchOn, bool rowAblated, bool laneMigrated) => laneMigrated || (switchOn && !rowAblated);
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

	/// <summary>CONSOLIDATE-FINISH slice L2 (LEGACY-API-CLOSE): the text on the two owner-only lease members. They stay for the row-off branches of the seam and for
	/// implementers without tokens; no module calls them (BotLegacyLeaseApiTest pins the callers by name). Removal waits for the rows to be retired.</summary>
	public static class LegacyLeaseCall
	{
		public const string Message = "Legacy owner-only lease call. Use BotMissionLease (End, EndExact, EndHeld, EndOwned, TakeFromCapture) or the token overloads.";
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

		/// <summary>M2-e proof counters (DEV callers only), read only: true when the unit has no live lease or another owner holds it. Changes nothing.</summary>
		public static bool DevUnheldBy(IBotUnitLeases leases, Actor actor, string owner) => leases.LeaseOf(actor)?.Owner != owner;

		/// <summary>Claim through a possibly-absent service: without one, every claim succeeds (the old behaviour).</summary>
		public static bool TryClaim(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) =>
			leases == null || leases.TryClaim(actor, owner, purpose, durationTicks);

		/// <summary>Claim that also reports the token. Without a service every claim succeeds and the token is 0 (unversioned).</summary>
		public static bool TryClaim(IBotUnitLeases leases, Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out long token)
		{
			token = 0;
			return leases == null || leases.TryClaim(actor, owner, purpose, durationTicks, out token);
		}

		/// <summary>Token-required release through a possibly-absent service: without one it "succeeds" (nothing is held).</summary>
		public static bool Release(IBotUnitLeases leases, Actor actor, string owner, long token) =>
			leases == null || leases.Release(actor, owner, token);

		/// <summary>LEGACY transfer that returns the new token. Without a service the transfer "succeeds" and reports 1, the same value an implementer without tokens reports; 0 = the unit is gone.</summary>
		public static long TransferLease(IBotUnitLeases leases, Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			leases == null ? 1 : leases.TransferLease(actor, newOwner, purpose, durationTicks);

		/// <summary>Token-required transfer (expected owner + token). Without a service it "succeeds" and reports 1; 0 = refused or the unit is gone.</summary>
		public static long TransferLease(IBotUnitLeases leases, Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			leases == null ? 1 : leases.TransferLease(actor, expectedOwner, expectedToken, newOwner, purpose, durationTicks);

		/// <summary>Order admission through a possibly-absent service: without one every order is admitted (the old behaviour).</summary>
		public static bool Admits(IBotUnitLeases leases, Actor actor, string owner, long token) =>
			leases == null || leases.Admits(actor, owner, token);

		/// <summary>Renew the exact lease through a possibly-absent service: without one it "succeeds" (nothing is held, nothing can be stale).</summary>
		public static bool TryRenewExpected(IBotUnitLeases leases, Actor actor, string owner, long expectedToken, BotLeasePurpose purpose, int durationTicks) =>
			leases == null || leases.TryRenewExpected(actor, owner, expectedToken, purpose, durationTicks);

		/// <summary>Begin a new mission through a possibly-absent service: without one it "succeeds" with revision 0.</summary>
		public static bool BeginMission(IBotUnitLeases leases, Actor actor, string owner, long expectedToken, int durationTicks, out int revision)
		{
			revision = 0;
			return leases == null || leases.BeginMission(actor, owner, expectedToken, durationTicks, out revision);
		}

		public static bool IsClaimedByOther(IBotUnitLeases leases, Actor actor, string owner) =>
			leases != null && leases.IsClaimedByOther(actor, owner);

		/// <summary>CONSOLIDATE-FINISH L1: no lease service (classic) = no migrated lane.</summary>
		public static bool IsMigratedLane(IBotUnitLeases leases, string issuer) => leases != null && leases.IsMigratedLane(issuer);

	}
}
