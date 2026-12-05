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
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>UBA-CORE-02 (UA-14): what is known about a lease key. Unknown = the actor is gone: never to be read as released or done.</summary>
	public enum BotLeaseState { Free, Expired, Active, Unknown }

	/// <summary>Result of a strict (migrated lane) lease operation. Unknown is a third answer, not a form of Done.</summary>
	public enum BotLeaseOutcome { Done, Refused, Unknown }

	/// <summary>
	/// The lease table itself, free of world state so tests can drive it with plain keys. One unexpired lease per key;
	/// the same owner may re-claim (and change purpose), a different owner is refused until release or expiry.
	/// </summary>
	public sealed class BotLeaseTable<TKey>
	{
		readonly Dictionary<TKey, BotLease> leases = new();
		long lastToken; // the last token handed out (BotLease.Token = Serial = Generation): one per new lease, kept through a same-owner same-purpose renewal

		/// <summary>UBA-CORE-01 switch (LeaseGenerationTokens): false = tokens are still issued and reported, but no token-required release, transfer or admission is ever refused for a stale one.</summary>
		public bool EnforceGenerations { get; set; }

		/// <summary>UBA-CORE-01b: true once the 64-bit counter is used up (unreachable in play). Fail closed: no new lease, preempt or transfer is made, and nothing ever repeats or reuses 0.</summary>
		public bool TokensExhausted => lastToken == long.MaxValue;

		/// <summary>Raised once per lease that ends (observation only: a handler must not touch the table). An event, so several subscribers (decision log, squad book) never replace one another.</summary>
		public event Action<BotLeaseEnd<TKey>> OnEnded;

		/// <summary>
		/// UBA-CORE-02 (UA-12/UA-14): is this key gone (the actor died, left the world, or changed owner: captured, mind controlled)? null = nothing is ever gone
		/// (the old behaviour). A gone key reads as NO lease everywhere, WITHOUT mutating (the order gate evaluates purely), and every mutating
		/// entry drops its lease first with a Gone end event, so a unit that is captured and freed again never gets its old lease or token back.
		/// </summary>
		public Func<TKey, bool> IsGone { get; set; }

		bool GoneKey(TKey key) => IsGone != null && IsGone(key);

		bool Live(TKey key, BotLease l, int now) => Active(l, now) && !GoneKey(key);

		BotLeaseEndReason EndReason(TKey key, BotLease l, int now, BotLeaseEndReason whileLive) =>
			GoneKey(key) ? BotLeaseEndReason.Gone : Active(l, now) ? whileLive : BotLeaseEndReason.Expired;

		/// <param name="startToken">The last token already used; only a test passes it (to reach exhaustion).</param>
		public BotLeaseTable(bool enforceGenerations = false, long startToken = 0)
		{
			EnforceGenerations = enforceGenerations;
			lastToken = startToken < 0 ? 0 : startToken;
		}

		public int Count => leases.Count;

		static bool Active(BotLease l, int now) => now < l.ExpiresTick;

		/// <summary>The next token, never 0 and never repeated; 0 once the counter is exhausted (callers then change nothing).</summary>
		long NextToken() => lastToken == long.MaxValue ? 0 : ++lastToken;

		void Notify(TKey key, BotLease l, BotLeaseEndReason reason, int now) =>
			Deliver(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, reason, now));

		/// <summary>
		/// UBA-CORE-02 (throwing handler): every subscriber is served even when one throws; the first failure is raised as one exception after
		/// the delivery, so a faulty observer can neither hide an end from the others nor leave a half-announced group. State is stored before this runs.
		/// </summary>
		void Deliver(BotLeaseEnd<TKey> end, List<Exception> failures = null)
		{
			var handlers = OnEnded;
			if (handlers == null)
				return;

			var own = failures == null;
			failures ??= [];
			foreach (var h in handlers.GetInvocationList())
			{
				try { ((Action<BotLeaseEnd<TKey>>)h)(end); }
				catch (Exception e) { failures.Add(e); }
			}

			if (own && failures.Count > 0)
				throw failures.Count == 1 ? new AggregateException(failures[0]) : new AggregateException(failures);
		}

		public bool TryClaim(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks) =>
			TryClaim(key, owner, purpose, now, durationTicks, out _);

		/// <summary>
		/// A new lease gets a fresh token. The same owner re-claiming a held lease renews it (same token, the expiry moves)
		/// unless the purpose changes: a new mission is a new lease with a new token (Serial included: one identity), and the
		/// old token goes stale. With the counter exhausted a NEW lease is refused (token 0); a renewal still works.
		/// </summary>
		public bool TryClaim(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks, out long token)
		{
			var known = leases.TryGetValue(key, out var l);
			var held = known && Live(key, l, now);
			if (held && l.Owner != owner)
			{
				token = 0;
				return false;
			}

			var renewal = held && l.Purpose == purpose;
			if (!renewal && TokensExhausted)
			{
				token = 0;
				return false;
			}

			token = renewal ? l.Token : NextToken();
			var expires = durationTicks > 0 ? now + durationTicks : int.MaxValue;
			leases[key] = new BotLease(owner, purpose, renewal ? l.AcquiredTick : now, expires, token);

			// STORE FIRST, then notify (Sol #2): a handler that reenters the table sees the successor and its changes are not overwritten.
			if (known && !held)
				Notify(key, l, GoneKey(key) ? BotLeaseEndReason.Gone : BotLeaseEndReason.Expired, now);
			else if (held && !renewal)
				Notify(key, l, BotLeaseEndReason.Released, now);

			return true;
		}

		/// <summary>LEGACY release: the owner's current lease, whatever its token, and without a known tick (-1 in the end event). It ignores tokens in every mode (R_LEASE_MERGE_01 #2): only the token-required overload below is guarded. There is deliberately NO three-argument overload, so a token can never bind to a tick by accident.</summary>
		public void Release(TKey key, string owner)
		{
			if (leases.TryGetValue(key, out var l) && l.Owner == owner)
			{
				leases.Remove(key);
				Notify(key, l, GoneKey(key) ? BotLeaseEndReason.Gone : BotLeaseEndReason.Released, -1);
			}
		}

		/// <summary>
		/// TOKEN-REQUIRED release. With tokens enforced the owner's lease is removed only when `token` is its current token, so a late
		/// release of an old lease cannot drop a newer one, and token 0 (no token) removes nothing. With tokens off the token is
		/// ignored (legacy behaviour). Returns true only when a lease was removed, so a duplicate release is a visible no-op.
		/// </summary>
		public bool Release(TKey key, string owner, long token, int now)
		{
			if (!leases.TryGetValue(key, out var l) || l.Owner != owner)
				return false;

			if (EnforceGenerations && l.Token != token)
				return false;

			leases.Remove(key);
			Notify(key, l, GoneKey(key) ? BotLeaseEndReason.Gone : BotLeaseEndReason.Released, now);
			return true;
		}

		/// <summary>Tokens still available (0 once exhausted).</summary>
		public long TokensRemaining => long.MaxValue - lastToken;

		/// <summary>Take the key over whoever holds it; returns the previous active owner (null if none). With the counter exhausted nothing changes (see <see cref="TryPreempt"/> for a success flag).</summary>
		public string Preempt(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks)
		{
			TryPreempt(key, owner, purpose, now, durationTicks, out var previous);
			return previous;
		}

		/// <summary>Preempt with an explicit result: false (and nothing changed) when the token counter is exhausted.</summary>
		public bool TryPreempt(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks, out string previous)
		{
			previous = null;
			if (TokensExhausted)
				return false;

			var known = leases.TryGetValue(key, out var l);
			previous = known && Live(key, l, now) ? l.Owner : null;
			leases[key] = new BotLease(owner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, NextToken());
			if (known)
				Notify(key, l, EndReason(key, l, now, BotLeaseEndReason.Preempted), now);

			return true;
		}

		/// <summary>
		/// All-or-nothing preemption of a group (R_LEASE_MERGE_02 #2/#3): either every key is taken over, or (not enough tokens left) NONE is
		/// and false is returned. The previous owners come back in key order. The ended events are published at once, after the whole group is
		/// stored; use the overload with `ends` to publish them later (the order gate publishes after dispatch).
		/// </summary>
		public bool TryPreemptAll(IReadOnlyList<TKey> keys, string owner, BotLeasePurpose purpose, int now, int durationTicks, out string[] previous)
		{
			if (!TryPreemptAll(keys, owner, purpose, now, durationTicks, out previous, out var ends))
				return false;

			Publish(ends);
			return true;
		}

		/// <summary>
		/// Same takeover, but the ended events are NOT raised: they come back in `ends` and the caller calls <see cref="Publish"/> when no
		/// handler may still change what it just committed (Sol, fix round 4: after the order is dispatched).
		/// </summary>
		public bool TryPreemptAll(IReadOnlyList<TKey> keys, string owner, BotLeasePurpose purpose, int now, int durationTicks, out string[] previous, out IReadOnlyList<BotLeaseEnd<TKey>> ends)
		{
			previous = new string[keys.Count];
			var list = new List<BotLeaseEnd<TKey>>();
			ends = list;
			if (TokensRemaining < keys.Count)
				return false;

			for (var i = 0; i < keys.Count; i++)
			{
				var known = leases.TryGetValue(keys[i], out var l);
				previous[i] = known && Live(keys[i], l, now) ? l.Owner : null;
				leases[keys[i]] = new BotLease(owner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, NextToken());
				if (known)
					list.Add(new BotLeaseEnd<TKey>(keys[i], l.Owner, l.Generation, EndReason(keys[i], l, now, BotLeaseEndReason.Preempted), now));
			}

			return true;
		}

		/// <summary>Raises the ended events collected by <see cref="TryPreemptAll(IReadOnlyList{TKey},string,BotLeasePurpose,int,int,out string[],out IReadOnlyList{BotLeaseEnd{TKey}})"/>.</summary>
		public void Publish(IReadOnlyList<BotLeaseEnd<TKey>> ends)
		{
			var failures = new List<Exception>();
			foreach (var end in ends)
				Deliver(end, failures);

			if (failures.Count > 0)
				throw new AggregateException(failures);
		}

		/// <summary>LEGACY handoff: re-key the lease to a new owner whoever held it (or was free). Returns the NEW token (0 = exhausted, nothing changed).</summary>
		public long Transfer(TKey key, string newOwner, BotLeasePurpose purpose, int now, int durationTicks)
		{
			if (TokensExhausted)
				return 0;

			var known = leases.TryGetValue(key, out var l);
			var token = NextToken();
			leases[key] = new BotLease(newOwner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, token);

			// STORE FIRST, then notify (Sol #2): the ended event of the old lease can reenter the table without being overwritten.
			if (known)
				Notify(key, l, EndReason(key, l, now, BotLeaseEndReason.Transferred), now);

			return token;
		}

		/// <summary>
		/// TOKEN-REQUIRED handoff (R_LEASE_MERGE_01 #1), atomic: the lease moves to `newOwner` only while the CURRENT active lease is
		/// `expectedOwner`'s and, with tokens enforced, `expectedToken` is its current token (0 never matches). A free or expired
		/// key is refused: a transfer hands a lease over, it does not create one. Returns the NEW token, or 0 when refused.
		/// </summary>
		public long Transfer(TKey key, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int now, int durationTicks)
		{
			if (!leases.TryGetValue(key, out var l) || !Live(key, l, now) || l.Owner != expectedOwner)
				return 0;

			if (EnforceGenerations && l.Token != expectedToken)
				return 0;

			return Transfer(key, newOwner, purpose, now, durationTicks);
		}

		/// <summary>
		/// Order admission (UBA-CORE-01, UA-02/05/06): may `owner` send an order for this key under `token`? Pure read.
		/// True when tokens are not enforced, the key is free or its lease expired, or the caller carries no token (0, the
		/// type-scoped gate still decides). Otherwise the lease owner must be the same module type and the token must
		/// be the lease's: a delayed order of the old owner after a handoff is refused before it is sent.
		/// </summary>
		public bool Admits(TKey key, string owner, long token, int now)
		{
			if (!EnforceGenerations || token == 0)
				return true;

			if (!leases.TryGetValue(key, out var l) || !Live(key, l, now))
				return true;

			return BotIssuer.TypeOf(l.Owner) == BotIssuer.TypeOf(owner) && l.Token == token;
		}

		public bool IsClaimedByOther(TKey key, string owner, int now) =>
			leases.TryGetValue(key, out var l) && Live(key, l, now) && l.Owner != owner;

		public BotLease? LeaseOf(TKey key, int now) =>
			leases.TryGetValue(key, out var l) && Live(key, l, now) ? l : null;

		/// <summary>Drops expired leases and those whose key is gone; returns (expired, gone).</summary>
		public (int Expired, int Gone) Prune(int now, Func<TKey, bool> gone)
		{
			var expired = 0;
			var dead = 0;
			var failures = new List<Exception>();
			foreach (var (key, l) in leases.ToList())
			{
				if (gone(key) || GoneKey(key))
				{
					leases.Remove(key);
					Deliver(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, BotLeaseEndReason.Gone, now), failures);
					dead++;
				}
				else if (!Active(l, now))
				{
					leases.Remove(key);
					Deliver(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, BotLeaseEndReason.Expired, now), failures);
					expired++;
				}
			}

			// UBA-CORE-02: the sweep always completes; a faulty observer is reported once, after every lease was handled.
			if (failures.Count > 0)
				throw new AggregateException(failures);

			return (expired, dead);
		}

		/// <summary>UBA-CORE-02 (UA-14): what is known about a key. Unknown (the actor is gone) is never reported as released, expired or done.</summary>
		public BotLeaseState Inspect(TKey key, int now, out BotLease lease)
		{
			lease = default;
			if (GoneKey(key))
				return BotLeaseState.Unknown;

			if (!leases.TryGetValue(key, out var l))
				return BotLeaseState.Free;

			if (!Active(l, now))
				return BotLeaseState.Expired;

			lease = l;
			return BotLeaseState.Active;
		}

		/// <summary>
		/// STRICT admission for a migrated lane, independent of the LeaseGenerationTokens switch: Done only for a live lease held by the same module
		/// type under exactly this token. A missing, expired or unknown (gone) lease, token 0, another module or a stale token is Refused
		/// (Unknown for a gone key). Pure read.
		/// </summary>
		public BotLeaseOutcome AdmitsExact(TKey key, string owner, long token, int now)
		{
			switch (Inspect(key, now, out var l))
			{
				case BotLeaseState.Unknown: return BotLeaseOutcome.Unknown;
				case BotLeaseState.Active when token != 0 && l.Token == token && BotIssuer.TypeOf(l.Owner) == BotIssuer.TypeOf(owner): return BotLeaseOutcome.Done;
				default: return BotLeaseOutcome.Refused;
			}
		}

		/// <summary>
		/// STRICT release for a migrated lane: removes the lease only when it is live, `owner`'s and its current token is `token` (0 never matches),
		/// whatever the switch says. Unknown for a gone key (its lease is dropped with a Gone event, the release itself is not claimed as done).
		/// </summary>
		public BotLeaseOutcome ReleaseExact(TKey key, string owner, long token, int now)
		{
			if (GoneKey(key))
			{
				if (leases.TryGetValue(key, out var dead))
				{
					leases.Remove(key);
					Notify(key, dead, BotLeaseEndReason.Gone, now);
				}

				return BotLeaseOutcome.Unknown;
			}

			if (token == 0 || !leases.TryGetValue(key, out var l) || !Active(l, now) || l.Owner != owner || l.Token != token)
				return BotLeaseOutcome.Refused;

			leases.Remove(key);
			Notify(key, l, BotLeaseEndReason.Released, now);
			return BotLeaseOutcome.Done;
		}

		/// <summary>
		/// STRICT compare-and-transfer for a migrated lane: moves the lease only while the live lease is `expectedOwner`'s under exactly
		/// `expectedToken` (0 never matches), whatever the switch says. Free, expired or unknown keys are refused; nothing changes on a refusal
		/// or when the counter is exhausted. `newToken` is the new lease's token on Done, else 0.
		/// </summary>
		public BotLeaseOutcome TransferExact(TKey key, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int now, int durationTicks, out long newToken)
		{
			newToken = 0;
			switch (Inspect(key, now, out var l))
			{
				case BotLeaseState.Unknown: return BotLeaseOutcome.Unknown;
				case BotLeaseState.Active when expectedToken != 0 && l.Token == expectedToken && l.Owner == expectedOwner:
					newToken = Transfer(key, newOwner, purpose, now, durationTicks);
					return newToken == 0 ? BotLeaseOutcome.Refused : BotLeaseOutcome.Done;
				default: return BotLeaseOutcome.Refused;
			}
		}

		/// <summary>The last token handed out; saved so a load can never hand an old token out again (UA-17).</summary>
		public long LastToken => lastToken;

		/// <summary>The live leases, for the save (UA-17).</summary>
		public List<(TKey Key, BotLease Lease)> Snapshot(int now)
		{
			var list = new List<(TKey, BotLease)>();
			foreach (var kv in leases)
				if (Live(kv.Key, kv.Value, now))
					list.Add((kv.Key, kv.Value));

			return list;
		}

		/// <summary>
		/// UA-17 load: the counter never drops below the saved value (nor below any restored token), so a token is never issued twice. A lease is restored
		/// only if its key is live, it has not expired, its token is a real one (&gt; 0) not above the saved counter, and the key holds none yet; anything else is
		/// dropped (fails closed: the module re-claims). Returns how many leases were restored. No ended event: nothing ended, nothing was announced before.
		/// </summary>
		public int Restore(long savedLastToken, IEnumerable<(TKey Key, BotLease Lease)> saved, int now)
		{
			var highest = savedLastToken < 0 ? 0 : savedLastToken;
			var list = saved?.ToList() ?? [];
			foreach (var (_, lease) in list)
				if (lease.Token > highest)
					highest = lease.Token;

			if (highest > lastToken)
				lastToken = highest;

			var restored = 0;
			foreach (var (key, lease) in list)
			{
				if (lease.Token <= 0 || lease.Token > savedLastToken || !Active(lease, now) || GoneKey(key) || leases.ContainsKey(key))
					continue;

				leases[key] = lease;
				restored++;
			}

			return restored;
		}

		/// <summary>UA-12: drops the leases of keys that are gone right now (captured, dead, out of world) with a Gone event each, store first. Cheap: no allocation when nothing is gone.</summary>
		public int SweepGone(int now)
		{
			if (IsGone == null || leases.Count == 0)
				return 0;

			sweepScratch.Clear();
			foreach (var kv in leases)
				if (IsGone(kv.Key))
					sweepScratch.Add((kv.Key, kv.Value));

			var dead = sweepScratch.ToArray();
			sweepScratch.Clear();
			foreach (var (key, _) in dead)
				leases.Remove(key);

			var failures = new List<Exception>();
			foreach (var (key, l) in dead)
				Deliver(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, BotLeaseEndReason.Gone, now), failures);

			if (failures.Count > 0)
				throw new AggregateException(failures);

			return dead.Length;
		}

		readonly List<(TKey Key, BotLease Lease)> sweepScratch = [];

		public IEnumerable<(TKey Key, BotLease Lease)> ActiveLeases(int now) =>
			leases.Where(kv => Live(kv.Key, kv.Value, now)).Select(kv => (kv.Key, kv.Value));
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("LC1 (AI_MASTER_PLAN §3, docs/design/AI_REVIEW_FRANSOTTO_2026-09-30.md): the unit-claim contract. Modules that",
		"send a unit on a long-lived job claim it here first and skip units another module holds. Load it for genericbot",
		"only: consumers that find no registry behave as before, so classic stays untouched.")]
	public class BotUnitLeaseRegistryInfo : ConditionalTraitInfo
	{
		[Desc("Ticks between prunes (expired leases, dead or lost units) and the debug.log summary.")]
		public readonly int PruneIntervalTicks = 250;

		[Desc("DESIGN §19.6: the order gate (Cameo's ModularBot) REFUSES a unit order from a module that does not hold the",
			"unit's lease. False = it only counts the conflicts (the default until its A/B).")]
		public readonly bool EnforceAtOrderGate = false;

		[Desc("UBA-CORE-01 (row lease_generation_tokens): with this on, a release or an order carrying a generation that is no longer the",
			"unit's lease generation (it was handed on or re-claimed) is refused, so a late release of an old owner cannot drop the new",
			"lease. Off = generations are still counted but nothing is refused: identical to before.")]
		public readonly bool LeaseGenerationTokens = false;

		[Desc("UBA-CORE-02: modules whose lane is migrated to exact leases. The order gate REFUSES their unit orders when the unit holds no live lease (missing, expired or gone), instead of letting",
			"them through as an unleased unit. Empty = no module is migrated: identical to before (UBA-LEASE-MIGRATE moves modules in).")]
		public readonly HashSet<string> MigratedModules = [];

		[Desc("Modules whose orders from an attack response (an emergency) take a claimed unit over instead of being",
			"refused; the old holder is told (IBotUnitLeaseLost).")]
		public readonly HashSet<string> EmergencyModules = ["SquadManagerBotModuleCA"];

		[Desc("Ticks an emergency keeps a preempted unit before the lease expires (its module may renew it).")]
		public readonly int EmergencyLeaseTicks = 500;

		[Desc("Two different modules ordering one unit within this many ticks count as a crossed order. 0 disables.")]
		public readonly int CrossedOrderWindowTicks = 100;

		public override object Create(ActorInitializer init) { return new BotUnitLeaseRegistry(init.Self, this); }
	}

	public class BotUnitLeaseRegistry : ConditionalTrait<BotUnitLeaseRegistryInfo>, IBotUnitLeases, IBotTick, IGameSaveTraitData
	{
		readonly World world;
		readonly OpenRA.Player player;
		readonly BotLeaseTable<Actor> table;
		BotPeriod prune; // STAGGER-06 D006: call-counted F1 K=PruneIntervalTicks (frozen across a disabled gap)
		bool pruneSeeded;
		AblationLatch ablateTokens;
		(int, int, int, int, int) lastSummary;

		// Telemetry: Denied counts the claims the contract refused because another module held the unit — each one
		// is a pair of competing orders that no longer happens (review P0b).
		public int Claims { get; private set; }
		public int Denied { get; private set; }
		public int Expired { get; private set; }
		public int Gone { get; private set; }

		public BotUnitLeaseRegistry(Actor self, BotUnitLeaseRegistryInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			table = new BotLeaseTable<Actor> { IsGone = IsGone };
			prune = BotPeriod.F1(world.WorldTick, 0, Info.PruneIntervalTicks);
		}

		bool IsGone(Actor a) => a.IsDead || !a.IsInWorld || a.Owner != player;

		bool IBotUnitLeases.TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) =>
			((IBotUnitLeases)this).TryClaim(actor, owner, purpose, durationTicks, out _);

		bool IBotUnitLeases.TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out long token)
		{
			token = 0;
			if (actor == null || IsGone(actor))
				return false;

			if (table.TryClaim(actor, owner, purpose, world.WorldTick, durationTicks, out token))
			{
				Claims++;
				return true;
			}

			Denied++;
#if CAMEO_DEV_LOGGING
			var holder = table.LeaseOf(actor, world.WorldTick);
			Log.Write("debug", $"AI ({player.ClientIndex}): LC1 lease denied: {owner} wanted {actor.Info.Name} {actor.ActorID} for {purpose}; {holder?.Owner} holds it for {holder?.Purpose} since tick {holder?.AcquiredTick} (tick {world.WorldTick})");
#endif
			return false;
		}

		void IBotUnitLeases.Release(Actor actor, string owner)
		{
			if (actor == null)
				return;

			// LEGACY, tokenless: counted so the migration (UBA-LEASE-MIGRATE) can see how many releases still carry no token.
			LegacyReleases++;
			table.Release(actor, owner);
		}

		bool IBotUnitLeases.Release(Actor actor, string owner, long token)
		{
			if (actor == null)
				return false;

			if (table.Release(actor, owner, token, world.WorldTick))
				return true;

			// A refused release for a stale or missing token is counted; a plain "nothing to release" is not.
			if (table.EnforceGenerations && table.LeaseOf(actor, world.WorldTick) is BotLease held && held.Owner == owner && held.Token != token)
				StaleRefused++;

			return false;
		}

		bool IBotUnitLeases.Admits(Actor actor, string owner, long token)
		{
			if (actor == null || table.Admits(actor, owner, token, world.WorldTick))
				return true;

			StaleRefused++;
			return false;
		}

		long IBotUnitLeases.TransferLease(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			actor == null || IsGone(actor) ? 0 : table.Transfer(actor, newOwner, purpose, world.WorldTick, durationTicks);

		long IBotUnitLeases.TransferLease(Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int durationTicks)
		{
			if (actor == null || IsGone(actor))
				return 0;

			var token = table.Transfer(actor, expectedOwner, expectedToken, newOwner, purpose, world.WorldTick, durationTicks);
			if (token == 0)
				StaleRefused++;

			return token;
		}

		/// <summary>UBA-CORE-01: token-required releases, transfers and orders refused for a stale or missing token (always 0 while LeaseGenerationTokens is off, except a transfer whose expected owner no longer holds the lease).</summary>
		public int StaleRefused { get; private set; }

		/// <summary>UBA-CORE-01b: releases that still carry no token (the legacy path; about 35 call sites until UBA-LEASE-MIGRATE).</summary>
		public int LegacyReleases { get; private set; }

		/// <summary>UBA-CORE-01 / UA-26: one record per lease that ends, for the decision log and the squad book. Observation only; subscribe with +=.</summary>
		public event Action<BotLeaseEnd<Actor>> LeaseEnded
		{
			add => table.OnEnded += value;
			remove => table.OnEnded -= value;
		}

		bool IBotUnitLeases.IsClaimedByOther(Actor actor, string owner) =>
			actor != null && table.IsClaimedByOther(actor, owner, world.WorldTick);

		BotLease? IBotUnitLeases.LeaseOf(Actor actor) => actor == null ? null : table.LeaseOf(actor, world.WorldTick);

		public int Preempts { get; private set; }

		bool IBotUnitLeases.Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks)
		{
			if (actor == null || IsGone(actor))
				return false;

			// False when the token counter is exhausted (nothing changed): the caller must not act as if it held the unit.
			if (!table.TryPreempt(actor, owner, purpose, world.WorldTick, durationTicks, out var previous))
				return false;

			Preempts++;
			TellPreempted(actor, previous, owner, purpose);
			return true;
		}

		/// <summary>
		/// Commits the emergency takeover of a whole group of units, ALL OR NOTHING (R_LEASE_MERGE_02): false (nothing changed) when the token
		/// counter cannot cover the group. Every lease is stored and NOTHING is announced here: the lease-ended events and the LeaseLost
		/// callbacks of the old holders come back as `afterDispatch`, which the caller runs only once the order is dispatched (Sol, fix round 4),
		/// so no handler can replace or release a freshly committed lease before the order that relies on it goes out.
		/// Dead or foreign units are skipped.
		/// </summary>
		public bool CommitPreemptions(IReadOnlyList<Actor> units, string owner, BotLeasePurpose purpose, int durationTicks, out Action afterDispatch)
		{
			afterDispatch = () => { };
			var live = new List<Actor>(units.Count);
			foreach (var u in units)
				if (u != null && !IsGone(u))
					live.Add(u);

			if (live.Count == 0)
				return true;

			if (!table.TryPreemptAll(live, owner, purpose, world.WorldTick, durationTicks, out var previous, out var ends))
				return false;

			Preempts += live.Count;
			afterDispatch = () =>
			{
				// UBA-CORE-02: a throwing end handler must not leave the old holders un-told after the order is out; every step runs, the first failure is raised last.
				var failures = new List<Exception>();
				try { table.Publish(ends); }
				catch (Exception e) { failures.Add(e); }

				for (var i = 0; i < live.Count; i++)
				{
					try { TellPreempted(live[i], previous[i], owner, purpose); }
					catch (Exception e) { failures.Add(e); }
				}

				if (failures.Count > 0)
					throw new AggregateException(failures);
			};

			return true;
		}

		void TellPreempted(Actor actor, string previous, string owner, BotLeasePurpose purpose)
		{
			if (previous == null || previous == owner)
				return;

			// UA-14: a holder no module answers to never heard of the loss. That is Unknown, counted, not silently "done".
			if (!HolderListens(previous))
				LeaseLostUnheard++;

#if CAMEO_DEV_LOGGING
			Log.Write("debug", $"AI ({player.ClientIndex}): LC1 lease preempted: {owner} took {actor.Info.Name} {actor.ActorID} from {previous} for {purpose} (tick {world.WorldTick})");
#endif
			// STAGGER_DESIGN_06 7.1: a gated bot's lease-lost notice is queued to its slot; every other bot, and a
			// gated bot in its own Running phase, is notified now, exactly as before.
			var bot = ModularBot.ActiveOf(player);
			if (bot == null || !bot.TryDefer(() => LeaseLostEvent.From(actor, previous, owner, (int)purpose)))
				NotifyLeaseLost(player, actor, previous, owner, purpose);
		}

		/// <summary>UBA-CORE-02 (UA-14): lease-lost notices whose holder type has no listening module (the loss is Unknown to it).</summary>
		public int LeaseLostUnheard { get; private set; }

		bool HolderListens(string previous)
		{
			foreach (var lost in player.PlayerActor.TraitsImplementing<IBotUnitLeaseLost>())
				if (lost.GetType().Name == previous)
					return true;

			return false;
		}

		/// <summary>Tells the holder named <paramref name="previous"/> (matched by trait type name) that an emergency took its unit.</summary>
		public static void NotifyLeaseLost(OpenRA.Player player, Actor actor, string previous, string newOwner, BotLeasePurpose purpose)
		{
			foreach (var lost in player.PlayerActor.TraitsImplementing<IBotUnitLeaseLost>())
				if (lost.GetType().Name == previous)
					lost.LeaseLost(actor, newOwner, purpose);
		}

		bool IBotUnitLeases.Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks)
		{
			if (actor == null || IsGone(actor))
				return false;

			table.Transfer(actor, newOwner, purpose, world.WorldTick, durationTicks);
			return true;
		}

		/// <summary>UBA-CORE-02: is this issuer's module type a migrated lane (strict leases)? Empty set = none.</summary>
		public bool IsMigratedLane(string issuer) =>
			issuer != null && Info.MigratedModules.Count > 0 && (Info.MigratedModules.Contains(issuer) || Info.MigratedModules.Contains(BotIssuer.TypeOf(issuer)));

		/// <summary>UBA-CORE-02: STRICT admission for a migrated lane (see <see cref="BotLeaseTable{TKey}.AdmitsExact"/>). Counted when refused.</summary>
		public BotLeaseOutcome AdmitsExact(Actor actor, string owner, long token)
		{
			if (actor == null)
				return BotLeaseOutcome.Unknown;

			var outcome = table.AdmitsExact(actor, owner, token, world.WorldTick);
			if (outcome != BotLeaseOutcome.Done)
				StaleRefused++;

			return outcome;
		}

		/// <summary>UBA-CORE-02: STRICT release by exact token (0 fails). Unknown for a gone actor.</summary>
		public BotLeaseOutcome ReleaseExact(Actor actor, string owner, long token)
		{
			if (actor == null)
				return BotLeaseOutcome.Unknown;

			var outcome = table.ReleaseExact(actor, owner, token, world.WorldTick);
			if (outcome == BotLeaseOutcome.Refused)
				StaleRefused++;

			return outcome;
		}

		/// <summary>UBA-CORE-02: STRICT compare-and-transfer with the expected old owner and token.</summary>
		public BotLeaseOutcome TransferExact(Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int durationTicks, out long newToken)
		{
			newToken = 0;
			if (actor == null)
				return BotLeaseOutcome.Unknown;

			var outcome = table.TransferExact(actor, expectedOwner, expectedToken, newOwner, purpose, world.WorldTick, durationTicks, out newToken);
			if (outcome == BotLeaseOutcome.Refused)
				StaleRefused++;

			return outcome;
		}

		/// <summary>UA-17: the token counter and the live leases are saved so a load neither reissues an old token nor loses a lease the saved modules still believe they hold.</summary>
		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			if (IsTraitDisabled)
				return null;

			var nodes = new List<MiniYamlNode> { new("LastToken", table.LastToken.ToString(System.Globalization.CultureInfo.InvariantCulture)) };
			foreach (var (actor, lease) in table.Snapshot(world.WorldTick))
				nodes.Add(new MiniYamlNode("Lease@" + actor.ActorID.ToString(System.Globalization.CultureInfo.InvariantCulture), BotLeaseCodec.Encode(lease)));

			return nodes;
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			if (self.World.IsReplay)
				return;

			var lastToken = 0L;
			var saved = new List<(Actor, BotLease)>();
			foreach (var node in data.Nodes)
			{
				if (node.Key == "LastToken")
					long.TryParse(node.Value.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out lastToken);
				else if (node.Key.StartsWith("Lease@", StringComparison.Ordinal)
					&& uint.TryParse(node.Key.AsSpan(6), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id)
					&& world.GetActorById(id) is Actor actor && BotLeaseCodec.TryDecode(node.Value.Value, out var lease))
					saved.Add((actor, lease));
			}

			// Fails closed: whatever cannot be read or whose actor is gone is dropped (the module re-claims); the counter only goes up.
			RestoredLeases = table.Restore(lastToken, saved, world.WorldTick);
		}

		/// <summary>UBA-CORE-02 (UA-17): leases restored by the last load (DEV and tests).</summary>
		public int RestoredLeases { get; private set; }

		/// <summary>Every unexpired lease, for the ownership watchdog (LC5) and tests.</summary>
		public IEnumerable<(Actor Actor, BotLease Lease)> ActiveLeases => table.ActiveLeases(world.WorldTick);

		void IBotTick.BotTick(IBot bot)
		{
			// QW-B: the initial countdown is phase + 1 (design section 15); the reload is unchanged. Phase 0 (the default, and
			// one bot) makes the first call prune, exactly as the old initial countdown of 0 did. Seeded at the first call
			// (call 1 is at the visit tick, so r = v - 1).
			var pruneClock = BotVisitClock.Of(bot);
			if (!pruneSeeded)
			{
				// UBA-CORE-01: the switch and its DEV ablation row are read once, at the first tick (the lobby option cannot change in a game).
				table.EnforceGenerations = Info.LeaseGenerationTokens && !ablateTokens.Off(player, AblationIds.LeaseGenerationTokens);
				pruneSeeded = true;
				prune = BotPeriod.F1(pruneClock.VisitTick - 1, BotSlotPhases.Resolve(bot, Info.PruneIntervalTicks, 0) + 1, Info.PruneIntervalTicks);
			}

			// UA-12: a captured or dead unit loses its lease on the next visit, not only at the prune.
			Gone += table.SweepGone(world.WorldTick);

			if (!prune.TryFire(pruneClock))
				return;

			var (expired, gone) = table.Prune(world.WorldTick, IsGone);
			Expired += expired;
			Gone += gone;
			var summary = (table.Count, Claims, Denied, Expired, Gone);
			if (summary != lastSummary)
			{
#if CAMEO_DEV_LOGGING
				Log.Write("debug", $"AI ({player.ClientIndex}): LC1 leases: {table.Count} held, claims {Claims}, denied {Denied}, expired {Expired}, gone {Gone} at tick {world.WorldTick}");
#endif
			}

			lastSummary = summary;
		}
	}

	/// <summary>UA-17: the text form of a saved lease, world-free so tests can exercise it. owner|purpose|acquired|expires|token.</summary>
	public static class BotLeaseCodec
	{
		public static string Encode(BotLease l) =>
			string.Join("|", l.Owner, ((int)l.Purpose).ToString(System.Globalization.CultureInfo.InvariantCulture), l.AcquiredTick.ToString(System.Globalization.CultureInfo.InvariantCulture),
				l.ExpiresTick.ToString(System.Globalization.CultureInfo.InvariantCulture), l.Token.ToString(System.Globalization.CultureInfo.InvariantCulture));

		public static bool TryDecode(string text, out BotLease lease)
		{
			lease = default;
			var parts = text?.Split('|');
			if (parts == null || parts.Length != 5 || parts[0].Length == 0)
				return false;

			var ic = System.Globalization.CultureInfo.InvariantCulture;
			if (!int.TryParse(parts[1], System.Globalization.NumberStyles.None, ic, out var purpose) || !Enum.IsDefined(typeof(BotLeasePurpose), purpose)
				|| !int.TryParse(parts[2], System.Globalization.NumberStyles.AllowLeadingSign, ic, out var acquired)
				|| !int.TryParse(parts[3], System.Globalization.NumberStyles.AllowLeadingSign, ic, out var expires)
				|| !long.TryParse(parts[4], System.Globalization.NumberStyles.None, ic, out var token) || token <= 0)
				return false;

			lease = new BotLease(parts[0], (BotLeasePurpose)purpose, acquired, expires, token);
			return true;
		}
	}
}
