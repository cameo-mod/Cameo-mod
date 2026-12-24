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

		public const int PartingLimit = 3200;
		public bool StrictParting { get; init; }
		public Func<bool> PartingReady { get; init; }

		public bool ScopedParting(string owner) => StrictParting && (PartingReady == null || PartingReady()) && owner is
			"GarrisonContestBotModule" or "LoadCargoBotModuleAS" or "LoadGarrisonerBotModuleCA"
			or "EngineerBotModule" or "GarrisonDefenseBotModule" or "FransTransportCommanderBotModule";

#if CAMEO_DEV_LOGGING
		public long LeaseClamped { get; private set; }
		public long TicketlessEndRefused { get; private set; }
		public long ReleaseNoopNolease { get; private set; }
		public long ReleaseRefusedPinned { get; private set; }
#endif

		bool Bound(bool scoped, int now, ref int duration)
		{
			if (!scoped)
				return true;

			var clamp = duration <= 0 || duration > PartingLimit;
			if (clamp)
				duration = PartingLimit;

			// Reserve MaxValue for the legacy perpetual sentinel.
			if ((long)now + duration >= int.MaxValue)
				return false;

#if CAMEO_DEV_LOGGING
			if (clamp)
				LeaseClamped++;
#endif
			return true;
		}

		// Defensive first touch of a pre-migration lease. Never extend a previous deadline.
		void LimitLegacy(TKey key, string owner, int now)
		{
			if (Marked(key, owner) && leases.TryGetValue(key, out var l) && l.Owner == owner
				&& ((long)l.ExpiresTick - now > PartingLimit || l.ExpiresTick == int.MaxValue))
			{
				leases[key] = l with { ExpiresTick = (int)Math.Min(int.MaxValue - 1L, (long)now + PartingLimit) };
#if CAMEO_DEV_LOGGING
				LeaseClamped++;
#endif
			}
		}

		PartingBook<TKey> parts;

		public PartingBook<TKey> Parting(int capacity)
		{
			if (!StrictParting || capacity <= 0)
				throw new InvalidOperationException("Parting requires an enabled bounded queue.");

			return parts ??= new PartingBook<TKey>(this, capacity);
		}

		public PartingReleaseResult ReleaseExpected(TKey key, string owner, long token, int revision, int now)
		{
			if (!StrictParting || (!Marked(key, owner) && !ScopedParting(owner)))
				return PartingReleaseResult.Refused;

			LimitLegacy(key, owner, now);
			if (token <= 0 || revision < 0)
			{
#if CAMEO_DEV_LOGGING
				TicketlessEndRefused++;
#endif
				return PartingReleaseResult.Refused;
			}

			// New purpose always issues a new token. Same-purpose BeginMission advances Revision.
			if (!Marked(key, owner) || !leases.TryGetValue(key, out var lease) || !Live(key, lease, now) ||
				lease.Owner != owner || lease.Token != token || lease.Revision != revision)
			{
#if CAMEO_DEV_LOGGING
				ReleaseNoopNolease++;
#endif
				return PartingReleaseResult.NoLease;
			}

			if (parts?.Reserved(key, token, revision) == true)
			{
#if CAMEO_DEV_LOGGING
				ReleaseRefusedPinned++;
#endif
				return PartingReleaseResult.Refused;
			}

			Drop(key);
			Notify(key, lease, BotLeaseEndReason.Released, now);
			return PartingReleaseResult.Released;
		}

		// A marker belongs to the issued token. Renewals retain it. New holders cannot inherit it.
		Dictionary<TKey, long> marked;

		public bool Marked(TKey key, string owner) =>
			marked != null && marked.TryGetValue(key, out var token) &&
			leases.TryGetValue(key, out var lease) && lease.Owner == owner && lease.Token == token;

		void PutScoped(TKey key, BotLease lease, bool scoped)
		{
			Put(key, lease);
			if (scoped)
				(marked ??= new Dictionary<TKey, long>())[key] = lease.Token;
			else
				marked?.Remove(key);
		}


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

		/// <summary>
		/// UBA-CORE-02 fix round 1 (Fable B2): the key's identity stamp at the time its lease was stored (for an actor: Actor.Generation, which the engine raises on EVERY owner change).
		/// A stamp that no longer matches means the unit was captured (and may have come back) since: the lease is dead even if the unit looks live again. null = no stamps.
		/// </summary>
		public Func<TKey, long> Stamp { get; set; }

		readonly Dictionary<TKey, long> stamps = new();

		bool GoneKey(TKey key) => (IsGone != null && IsGone(key)) || (Stamp != null && stamps.TryGetValue(key, out var at) && Stamp(key) != at);

		void Put(TKey key, BotLease lease)
		{
			leases[key] = lease;
			if (Stamp != null)
				stamps[key] = Stamp(key);
		}

		void Drop(TKey key)
		{
			marked?.Remove(key);
			leases.Remove(key);
			stamps.Remove(key);
		}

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
		void Deliver(BotLeaseEnd<TKey> end)
		{
			List<Exception> failures = null;
			DeliverTo(end, ref failures);
			Raise(failures);
		}

		// The failure list is created only when a handler actually throws (no allocation on the normal path).
		void DeliverTo(BotLeaseEnd<TKey> end, ref List<Exception> failures)
		{
			var handlers = OnEnded;
			if (handlers == null)
				return;

			foreach (var h in handlers.GetInvocationList())
			{
				try { ((Action<BotLeaseEnd<TKey>>)h)(end); }
				catch (Exception e) { (failures ??= []).Add(e); }
			}
		}

		static void Raise(List<Exception> failures)
		{
			if (failures != null && failures.Count > 0)
				throw new AggregateException(failures);
		}

		public bool TryClaim(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks) =>
			TryClaim(key, owner, purpose, now, durationTicks, out _);

		/// <summary>
		/// A new lease gets a fresh token. The same owner re-claiming a held lease renews it (same token, the expiry moves)
		/// unless the purpose changes: a new mission is a new lease with a new token (Serial included: one identity), and the
		/// old token goes stale. With the counter exhausted a NEW lease is refused (token 0); a renewal still works.
		/// </summary>
		public bool TryClaim(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks, out long token) =>
			TryClaim(key, owner, purpose, now, durationTicks, out token, out _);

		/// <summary>
		/// M2-e E2 (design 01 section 2.1, "Idle yields"): a lease held for <see cref="BotLeasePurpose.Idle"/> yields to ANY claim by another owner. The claim succeeds, the Idle lease ends
		/// with <see cref="BotLeaseEndReason.Taken"/>, and the lease it replaced is reported in `yielded` (so the registry can tell the pool's owner). A lease of any other purpose still refuses
		/// another owner. `yielded` is null on every other outcome.
		/// </summary>
		public bool TryClaim(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks, out long token, out BotLease? yielded) =>
			TryClaim(key, owner, purpose, now, durationTicks, out token, out yielded, out _);

		public bool TryClaim(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks,
			out long token, out BotLease? yielded, out BotLease issued)
		{
			issued = default;
			yielded = null;
			var known = leases.TryGetValue(key, out var l);
			var held = known && Live(key, l, now);
			var yields = held && l.Owner != owner && l.Purpose == BotLeasePurpose.Idle;
			if (held && l.Owner != owner && !yields)
			{
				token = 0;
				return false;
			}

			var renewal = held && !yields && l.Purpose == purpose;
			var scoped = ScopedParting(owner) || (renewal && Marked(key, owner));
			if ((!renewal && TokensExhausted) || !Bound(scoped, now, ref durationTicks))
			{
				token = 0;
				return false;
			}

			token = renewal ? l.Token : NextToken();
			var expires = durationTicks > 0 ? now + durationTicks : int.MaxValue;
			var endReason = known && !held ? (GoneKey(key) ? BotLeaseEndReason.Gone : BotLeaseEndReason.Expired) : BotLeaseEndReason.Released; // judged BEFORE the store re-stamps the key
			issued = new BotLease(owner, purpose, renewal ? l.AcquiredTick : now, expires, token, renewal ? l.Revision : 0);
			PutScoped(key, issued, scoped);

			// STORE FIRST, then notify (Sol #2): a handler that reenters the table sees the successor and its changes are not overwritten.
			if (known && !held)
				Notify(key, l, endReason, now);
			else if (held && !renewal)
				Notify(key, l, yields ? BotLeaseEndReason.Taken : BotLeaseEndReason.Released, now);

			if (yields)
				yielded = l;

			return true;
		}

		/// <summary>LEGACY release: the owner's current lease, whatever its token, and without a known tick (-1 in the end event). It ignores tokens in every mode (R_LEASE_MERGE_01 #2): only the token-required overload below is guarded. There is deliberately NO three-argument overload, so a token can never bind to a tick by accident.</summary>
		public void Release(TKey key, string owner)
		{
			if (Marked(key, owner))
			{
#if CAMEO_DEV_LOGGING
				TicketlessEndRefused++;
#endif
				return;
			}

			if (leases.TryGetValue(key, out var l) && l.Owner == owner)
			{
				var reason = GoneKey(key) ? BotLeaseEndReason.Gone : BotLeaseEndReason.Released;
				Drop(key);
				Notify(key, l, reason, -1);
			}
		}

		/// <summary>
		/// TOKEN-REQUIRED release. With tokens enforced the owner's lease is removed only when `token` is its current token, so a late
		/// release of an old lease cannot drop a newer one, and token 0 (no token) removes nothing. With tokens off the token is
		/// ignored (legacy behaviour). Returns true only when a lease was removed, so a duplicate release is a visible no-op.
		/// </summary>
		public bool Release(TKey key, string owner, long token, int now)
		{
			if (Marked(key, owner))
			{
				ReleaseExpected(key, owner, 0, -1, now);
				return false;
			}

			if (!leases.TryGetValue(key, out var l) || l.Owner != owner)
				return false;

			if (EnforceGenerations && l.Token != token)
				return false;

			var reason = GoneKey(key) ? BotLeaseEndReason.Gone : BotLeaseEndReason.Released;
			Drop(key);
			Notify(key, l, reason, now);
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
			var scoped = ScopedParting(owner);
			if (TokensExhausted || !Bound(scoped, now, ref durationTicks))
				return false;

			var known = leases.TryGetValue(key, out var l);
			previous = known && Live(key, l, now) ? l.Owner : null;
			var reason = known ? EndReason(key, l, now, BotLeaseEndReason.Preempted) : default;
			PutScoped(key, new BotLease(owner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, NextToken()), scoped);
			if (known)
				Notify(key, l, reason, now);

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
			// Code Monkey review 83c56eca, finding 4: a repeated key spends one token, so the gate counts DISTINCT keys (the set is built only when the plain count is short).
			if (TokensRemaining < keys.Count && TokensRemaining < new HashSet<TKey>(keys).Count)
				return false;
			var scoped = ScopedParting(owner);
			if (!Bound(scoped, now, ref durationTicks))
				return false;

			var before = lastToken; // S13 L2: a stored token above this was issued by THIS call
			for (var i = 0; i < keys.Count; i++)
			{
				var known = leases.TryGetValue(keys[i], out var l);

				// S13 L2 (latent: the one caller passes each unit once): a key listed twice is taken ONCE. The repeat reports the first answer,
				// spends no second token and queues no ended event for the lease this call just made.
				if (known && l.Token > before)
				{
					for (var j = 0; j < i; j++)
					{
						if (EqualityComparer<TKey>.Default.Equals(keys[j], keys[i]))
						{
							previous[i] = previous[j];
							break;
						}
					}

					continue;
				}

				previous[i] = known && Live(keys[i], l, now) ? l.Owner : null;
				var reason = known ? EndReason(keys[i], l, now, BotLeaseEndReason.Preempted) : default;
				PutScoped(keys[i], new BotLease(owner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, NextToken()), scoped);
				if (known)
					list.Add(new BotLeaseEnd<TKey>(keys[i], l.Owner, l.Generation, reason, now));
			}

			return true;
		}

		/// <summary>Raises the ended events collected by <see cref="TryPreemptAll(IReadOnlyList{TKey},string,BotLeasePurpose,int,int,out string[],out IReadOnlyList{BotLeaseEnd{TKey}})"/>.</summary>
		public void Publish(IReadOnlyList<BotLeaseEnd<TKey>> ends)
		{
			List<Exception> failures = null;
			foreach (var end in ends)
				DeliverTo(end, ref failures);

			Raise(failures);
		}

		/// <summary>LEGACY handoff: re-key the lease to a new owner whoever held it (or was free). Returns the NEW token (0 = exhausted, nothing changed).</summary>
		public long Transfer(TKey key, string newOwner, BotLeasePurpose purpose, int now, int durationTicks)
		{
			var scoped = ScopedParting(newOwner);
			if (TokensExhausted || !Bound(scoped, now, ref durationTicks))
				return 0;

			var known = leases.TryGetValue(key, out var l);
			var token = NextToken();
			var reason = known ? EndReason(key, l, now, BotLeaseEndReason.Transferred) : default;
			PutScoped(key, new BotLease(newOwner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, token), scoped);

			// STORE FIRST, then notify (Sol #2): the ended event of the old lease can reenter the table without being overwritten.
			if (known)
				Notify(key, l, reason, now);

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

			if ((EnforceGenerations || Marked(key, expectedOwner)) && l.Token != expectedToken)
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

		/// <summary>
		/// UBA-CORE-02-STALE RENEW-EXACT: the expiry of the lease `owner` holds for `purpose` under `expectedToken` moves; token, revision and acquired
		/// tick stay. Refused (nothing changes) when the key is free, expired or gone (CORE-02 lifecycle), held by another owner or for another purpose, or the token is not the
		/// current one (0 never matches). Unlike <see cref="TryClaim(TKey,string,BotLeasePurpose,int,int,out long)"/> it never creates a lease.
		/// </summary>
		public bool TryRenewExpected(TKey key, string owner, long expectedToken, BotLeasePurpose purpose, int now, int durationTicks)
		{
			LimitLegacy(key, owner, now);
			if (expectedToken == 0 || !leases.TryGetValue(key, out var l) || !Live(key, l, now) || l.Owner != owner || l.Purpose != purpose || l.Token != expectedToken)
				return false;

			var scoped = ScopedParting(owner) || Marked(key, owner);
			if (!Bound(scoped, now, ref durationTicks))
				return false;

			PutScoped(key, l with { ExpiresTick = durationTicks > 0 ? now + durationTicks : int.MaxValue }, scoped);
			return true;
		}

		/// <summary>
		/// UBA-CORE-02-STALE NEW MISSION: the same lease (same token, same purpose, same acquired tick) gets revision + 1 and a new expiry, so orders queued
		/// under the old revision can be told apart from the new mission. Refused when the key is free or expired, held by another owner, or the token is
		/// not the current one (0 never matches). The revision cannot overflow in play; at int.MaxValue it is refused rather than wrapped.
		/// </summary>
		public bool BeginMission(TKey key, string owner, long expectedToken, int now, int durationTicks, out int revision)
		{
			revision = 0;
			LimitLegacy(key, owner, now);
			if (expectedToken == 0 || !leases.TryGetValue(key, out var l) || !Live(key, l, now) || l.Owner != owner || l.Token != expectedToken || l.Revision == int.MaxValue)
				return false;

			var scoped = ScopedParting(owner) || Marked(key, owner);
			if (!Bound(scoped, now, ref durationTicks))
				return false;

			revision = l.Revision + 1;
			PutScoped(key, l with { Revision = revision, ExpiresTick = durationTicks > 0 ? now + durationTicks : int.MaxValue }, scoped);
			return true;
		}

		// M2-e E2: an Idle holder is not a claim against anyone but itself (the pool yields to every module), so every other owner reads the unit as unclaimed.
		public bool IsClaimedByOther(TKey key, string owner, int now) =>
			leases.TryGetValue(key, out var l) && Live(key, l, now) && l.Owner != owner && l.Purpose != BotLeasePurpose.Idle;

		public BotLease? LeaseOf(TKey key, int now) =>
			leases.TryGetValue(key, out var l) && Live(key, l, now) ? l : null;

		/// <summary>Drops expired leases and those whose key is gone; returns (expired, gone).</summary>
		public (int Expired, int Gone) Prune(int now, Func<TKey, bool> gone)
		{
			var expired = 0;
			var dead = 0;
			List<Exception> failures = null;
			foreach (var key in leases.Keys.ToList())
			{
				// S13 L1 (latent: no handler touches the table today): judge the lease that is stored NOW, not the copy taken before the sweep.
				// A handler of an earlier end may have released this key (nothing left to do) or claimed or renewed it (its live lease stays).
				if (!leases.TryGetValue(key, out var l))
					continue;

				if (gone(key) || GoneKey(key))
				{
					Drop(key);
					DeliverTo(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, BotLeaseEndReason.Gone, now), ref failures);
					dead++;
				}
				else if (!Active(l, now))
				{
					Drop(key);
					DeliverTo(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, BotLeaseEndReason.Expired, now), ref failures);
					expired++;
				}
			}

			// UBA-CORE-02: the sweep always completes; a faulty observer is reported once, after every lease was handled.
			Raise(failures);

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
			if (Marked(key, owner))
			{
				ReleaseExpected(key, owner, 0, -1, now);
				return BotLeaseOutcome.Refused;
			}

			if (leases.TryGetValue(key, out var current) && Marked(key, current.Owner))
				return BotLeaseOutcome.Refused;

			if (GoneKey(key))
			{
				if (leases.TryGetValue(key, out var dead))
				{
					Drop(key);
					Notify(key, dead, BotLeaseEndReason.Gone, now);
				}

				return BotLeaseOutcome.Unknown;
			}

			if (token == 0 || !leases.TryGetValue(key, out var l) || !Active(l, now) || l.Owner != owner || l.Token != token)
				return BotLeaseOutcome.Refused;

			Drop(key);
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

		/// <summary>How far above the highest token seen the counter jumps after a load whose saved counter could not be read.</summary>
		public const long RestoreUntrustedGap = 1L << 32;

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
		public int Restore(long savedLastToken, IEnumerable<(TKey Key, BotLease Lease)> saved, int now, bool counterTrusted = true)
		{
			var highest = savedLastToken < 0 ? 0 : savedLastToken;
			var list = saved?.ToList() ?? [];
			foreach (var (_, lease) in list)
				if (lease.Token > highest)
					highest = lease.Token;

			// F3 (Fable): an unreadable counter cannot bound the tokens of leases that ended before the save, so jump far above everything seen
			// (tokens are issued one at a time: 2^32 is never reached in play) and restore nothing.
			if (!counterTrusted)
				highest = Math.Min(long.MaxValue - 1, highest + RestoreUntrustedGap);

			if (highest > lastToken)
				lastToken = highest;

			if (!counterTrusted)
				return 0;

			var restored = 0;
			foreach (var (key, lease) in list)
			{
				// F2 (Fable): a lease without an expiry (duration 0) is a claim with no heartbeat failsafe: never brought back by a load.
				if (lease.Token <= 0 || lease.Token > savedLastToken || !Active(lease, now) || lease.ExpiresTick == int.MaxValue || GoneKey(key) || leases.ContainsKey(key))
					continue;

				// Saves lack mission revision and parting provenance. Preserve the high-water mark only.
				if (ScopedParting(lease.Owner))
					continue;

				Put(key, lease);
				restored++;
			}

			return restored;
		}

		/// <summary>UA-12: drops the leases of keys that are gone right now (captured, dead, out of world) with a Gone event each, store first. Cheap: no allocation when nothing is gone.</summary>
		public int SweepGone(int now)
		{
			if ((IsGone == null && Stamp == null) || leases.Count == 0)
				return 0;

			// No allocation while nothing is gone: the scratch list is reused and the failure list is created only on a throw. A handler that calls SweepGone again meets an empty scratch.
			sweepScratch.Clear();
			foreach (var kv in leases)
				if (GoneKey(kv.Key))
					sweepScratch.Add((kv.Key, kv.Value));

			if (sweepScratch.Count == 0)
				return 0;

			var dead = sweepScratch.ToArray();
			sweepScratch.Clear();
			foreach (var (key, _) in dead)
				Drop(key);

			List<Exception> failures = null;
			foreach (var (key, l) in dead)
				DeliverTo(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, BotLeaseEndReason.Gone, now), ref failures);

			Raise(failures);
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

		[Desc("UBA-CORE-02-STALE (row stale_order_guard): a queued order carries the token and revision of the issuer's own lease on each unit and the order gate",
			"refuses it when that lease was replaced (a new lease, a transfer, or BeginMission) between queueing and dispatch. A plain renewal keeps it valid.",
			"Off = nothing is captured or refused: identical to before.")]
		public readonly bool StaleOrderGuard = false;

		[Desc("UBA-LEASE-MIGRATE slice 1 (row lease_mission_callers): the migrated callers (MCV retarget, harvester reassign, squad move between squads) call BeginMission on a mission replacement and",
			"TryRenewExpected on a plain renewal. Off = they call TryClaim exactly as before. Meant to run with StaleOrderGuard: without it the revision is bumped but nothing reads it.")]
		public readonly bool MissionCallers = false;

		[Desc("CONSOLIDATE-FINISH slice R (row lease_exact_releases): the modules that end a lease through BotMissionLease.EndExact / EndHeld release it by its current token,",
			"so a late or repeated EndExact cannot drop a lease the same owner holds for ANOTHER purpose (it is kept and counted as a miss). Limit: a re-claim for the SAME purpose",
			"renews the one lease and keeps its token, so the table cannot tell the old job from the new one and a late release ends it; EndHeld ends whatever the owner holds.",
			"Neither call ever ends another owner's lease; for the same purpose and for EndHeld the lease that ends is exactly the one the legacy Release ended (for another purpose",
			"EndExact keeps a lease the legacy Release ended). Off = the legacy owner-only Release exactly as before. Meant to run with MissionCallers (the squad's other",
			"release path); it does not depend on LeaseGenerationTokens (the token passed is always the stored one, so the purpose check holds with that row off too).")]
		public readonly bool ExactReleases = false;

		[Desc("UBA-CORE-02 (row lease_lifecycle): the lease lifecycle. On: a dead or captured unit's lease is hidden at once and dropped within LeaseSweepIntervalTicks (5) ticks, a unit that changed owner (even if it came back) never",
			"gets its old lease or token back (Actor.Generation stamp), a unit inside a transport or garrison keeps its lease, and the registry saves its token counter and leases (restored: RestoredPurposes only).",
			"Off = identical to before: no liveness hook, no per-visit sweep, no save data.")]
		public readonly bool LeaseLifecycle = false;

		[Desc("UBA-CORE-02: purposes whose leases a load brings back, because their module saves its own state (the expansion planner saves its MCV leases). Every other lease is dropped on load,",
			"so a module that keeps no state never meets a lease it does not know. The token counter is always restored, so no token is ever issued twice.")]
		public readonly HashSet<string> RestoredPurposes = ["McvExpansion"];

		[Desc("UBA-CORE-02: modules whose lane is migrated to exact leases. The order gate REFUSES their unit orders when the unit holds no live lease (missing, expired or gone), instead of letting",
			"them through as an unleased unit. Empty = no module is migrated: identical to before (UBA-LEASE-MIGRATE moves modules in).")]
		public readonly HashSet<string> MigratedModules = [];

		[Desc("UBA-SPEC-01 L3-P (switch): the six parting sites (order, then release) go through BotMissionLease.OrderThenRelease. Off = the inline statements as before; the same orders and releases either way.")]
		public readonly bool PartingOrderHelper = false;
		[Desc("M2-c: transport Stop orders keep their existing owner's lease through the order drain, then let it expire after the short parting window. Off = the current order-then-release path.")]
		public readonly bool TransportPartingLease = false;

		[Desc("M2-c exact parting ends. Requires PartingOrderHelper and lifecycle. Keep disabled until the queue migration is complete.")]
		public readonly bool StrictParting = false;

		[Desc("Require a matching captured lease for transport and garrison entry orders at the order gate.")]
		public readonly bool StrictTransportOrders = false;

		[Desc("M2-e E2 (row idle_pool_lease): the squad manager's idle pool holds a lease (purpose Idle) for each pooled unit, so its own orders pass the strict order gate. The lease yields to every other module's claim.",
			"Off = the pool is unleased as before.")]
		public readonly bool IdlePoolLease = false;

		[Desc("M2-d (MCV single issuer): only the MCV expansion manager may order an MCV. The order gate refuses an MCV order from any other module (an emergency included;",
			"an order with no issuer passes and is counted), and the repair, beacon and scout look-unit selectors skip MCVs. The expansion planner reads the same switch.",
			"Off = identical to before.")]
		public readonly bool McvSingleIssuer = false;

		[Desc("Modules whose orders from an attack response (an emergency) take a claimed unit over instead of being",
			"refused; the old holder is told (IBotUnitLeaseLost).")]
		public readonly HashSet<string> EmergencyModules = ["SquadManagerBotModuleCA"];

		[Desc("Ticks an emergency keeps a preempted unit before the lease expires (its module may renew it).")]
		public readonly int EmergencyLeaseTicks = 500;

		[Desc("Two different modules ordering one unit within this many ticks count as a crossed order. 0 disables.")]
		public readonly int CrossedOrderWindowTicks = 100;

		[Desc("WIRE-FIX-01 A1 (row self_ability_orders): order names a unit's own trigger (issuer ExternalBotOrdersManager, the unit itself, no target) may issue although another module holds",
			"the unit's lease: the order passes the gate without a lease check and no lease changes hands. GrantConditionOnDeploy passes only while the unit is undeployed.",
			"Empty = no such pass: identical to before. The armed list is GrantConditionOnDeploy, GrantTimedConditionOnDeploy, Detonate (armed in its own commit after a DEV game).")]
		public readonly HashSet<string> SelfAbilityOrders = [];

		[Desc("WIRE-FIX-01 A1: ticks between two self-ability passes on ONE unit; inside the gap the order is judged as before (refused when another module holds the unit).",
			"A prior, clamped to 25..1500 (BotSelfAbility); it applies only to the pass, never to an unleased unit or to the holder's own orders.")]
		public readonly int SelfAbilityMinGapTicks = 250;

		public override object Create(ActorInitializer init) { return new BotUnitLeaseRegistry(init.Self, this); }
	}

	public class BotUnitLeaseRegistry : ConditionalTrait<BotUnitLeaseRegistryInfo>, IBotUnitLeases, IBotTick, IGameSaveTraitData
	{
		readonly World world;
		readonly OpenRA.Player player;
		readonly BotLeaseTable<Actor> table;
		BotPeriod prune; // STAGGER-06 D006: call-counted F1 K=PruneIntervalTicks (frozen across a disabled gap)
		bool pruneSeeded;
		// PERF-AUDIT (b): the gone sweep runs at most every LeaseSweepIntervalTicks.
		const int LeaseSweepIntervalTicks = 5;
		int nextGoneSweepTick;
		AblationLatch ablateTokens;
		AblationLatch ablateStale;
		AblationLatch ablateMissionCallers;
		AblationLatch ablateExactReleases;
		bool exactReady;
		bool exactOn;
		bool missionReady;
		bool missionOn;
		bool staleReady;
		bool staleOn;
		AblationLatch ablateLifecycle;
		bool lifecycleReady;
		bool lifecycleOn;
		(int, int, int, int, int, int, int) lastSummary;

		// Telemetry: Denied counts the claims the contract refused because another module held the unit — each one
		// is a pair of competing orders that no longer happens (review P0b).
		public int Claims { get; private set; }
		public int Denied { get; private set; }
		public int Expired { get; private set; }
		public int Gone { get; private set; }

		// WIRE-FIX-01 A1: the last self-ability pass per unit, and its two counts (reasons self_ability and self_ability_capped). Not saved: after a load every gap is open once.
		readonly BotSelfAbilityStamps<Actor> selfAbility = new();
		public int SelfAbilityPasses { get; private set; }
		public int SelfAbilityCapped { get; private set; }

		/// <summary>The tick of the unit's last self-ability pass, null when it had none. A read: the order gate's evaluation stays free of writes.</summary>
		public int? LastSelfAbilityPass(Actor unit) => selfAbility.LastPass(unit);

		/// <summary>Called by the order gate's RECORD step only, for a pass whose order was dispatched.</summary>
		public void NoteSelfAbilityPass(Actor unit)
		{
			selfAbility.NotePass(unit, world.WorldTick);
			SelfAbilityPasses++;
		}

		/// <summary>Called by the order gate's RECORD step only: a candidate inside its gap was refused by the ordinary lease verdict.</summary>
		public void NoteSelfAbilityCapped() => SelfAbilityCapped++;

		public BotUnitLeaseRegistry(Actor self, BotUnitLeaseRegistryInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			table = new BotLeaseTable<Actor>
			{
				StrictParting = info.StrictParting && info.PartingOrderHelper && info.LeaseLifecycle,
				PartingReady = info.StrictParting ? PartingReady : null
			};
			prune = BotPeriod.F1(world.WorldTick, 0, Info.PruneIntervalTicks);
		}

		/// <summary>
		/// The guard every mutating entry asks first (claim, preempt, transfer, group commit). Asking resolves the lifecycle row, so its hook is installed before the first lease is stored.
		/// Lifecycle off: the legacy meaning (dead, out of the world, or not ours). Lifecycle on: <see cref="LifecycleGone"/>, so a unit inside a transport or garrison can still be
		/// claimed, preempted and transferred, consistent with the sweep and the prune (Fable F1, UA-11).
		/// </summary>
		bool IsGone(Actor a) => IsGoneFor(LifecycleOn, a.IsDead, a.IsInWorld, a.Owner != player);

		/// <summary>The guard rule, world-free so a test can pin it: lifecycle on ignores "out of the world".</summary>
		public static bool IsGoneFor(bool lifecycleOn, bool dead, bool inWorld, bool foreign) =>
			dead || foreign || (!lifecycleOn && !inWorld);

		/// <summary>
		/// UBA-CORE-02 lifecycle meaning: dead, or owned by someone else (captured, mind controlled). Out of the world is NOT gone: a unit inside a transport or a garrison keeps its identity
		/// and its lease (Fable F1, UA-11). A capture and return is caught by the Actor.Generation stamp, not by this test.
		/// </summary>
		bool LifecycleGone(Actor a) => a.IsDead || a.Owner != player;

		/// <summary>UBA-CORE-02: row lease_lifecycle (switch + DEV ablation), read once; installs the liveness hook and the stamp only when on. Off = the table has neither.</summary>
		bool LifecycleOn
		{
			get
			{
				if (lifecycleReady)
					return lifecycleOn;

				lifecycleOn = Info.LeaseLifecycle && !ablateLifecycle.Off(player, AblationIds.LeaseLifecycle);
				lifecycleReady = true;
				if (lifecycleOn)
				{
					table.IsGone = LifecycleGone;
					table.Stamp = a => a.Generation;
				}

				return lifecycleOn;
			}
		}

		/// <summary>
		/// UBA-CORE-02-STALE (row stale_order_guard, switch `StaleOrderGuard`): queued orders carry the (token, revision) of the issuer's own lease and the order
		/// gate refuses one whose lease moved on. Read once, at first use (the lobby option cannot change in a game). Off = no stamp is captured, nothing is refused.
		/// </summary>
		public bool StaleOrderGuardOn
		{
			get
			{
				if (!staleReady)
				{
					staleOn = Info.StaleOrderGuard && !ablateStale.Off(player, AblationIds.StaleOrderGuard);
					staleReady = true;
				}

				return staleOn;
			}
		}

		/// <summary>
		/// UBA-LEASE-MIGRATE slice 1 (row lease_mission_callers, switch `MissionCallers`): the migrated callers use the exact verbs. Read once, at first use. Off = TryClaim as before.
		/// </summary>
		bool IBotUnitLeases.MissionCallers
		{
			get
			{
				if (!missionReady)
				{
					missionOn = Info.MissionCallers && !ablateMissionCallers.Off(player, AblationIds.LeaseMissionCallers);
					missionReady = true;
				}

				return missionOn;
			}
		}

		/// <summary>
		/// CONSOLIDATE-FINISH slice R (row lease_exact_releases, switch `ExactReleases`): module releases through BotMissionLease.EndExact / EndHeld go by token. Read once, at first use. Off = the legacy Release.
		/// </summary>
		bool IBotUnitLeases.ExactReleases
		{
			get
			{
				if (!exactReady)
				{
					exactOn = Info.ExactReleases && !ablateExactReleases.Off(player, AblationIds.LeaseExactReleases);
					exactReady = true;
				}

				return exactOn;
			}
		}

		/// <summary>CONSOLIDATE-FINISH slice R: exact releases that named a purpose the owner does not hold the unit for (nothing was released). Not 0 = a call-site bug.</summary>
		public int ExactReleaseMisses { get; private set; }

		void IBotUnitLeases.NoteExactReleaseMiss(Actor actor, string owner, BotLeasePurpose asked, BotLeasePurpose held)
		{
			ExactReleaseMisses++;
#if CAMEO_DEV_LOGGING
			// One line for the first miss and then every 64th: enough to find the call site, never a flood.
			if ((ExactReleaseMisses & 63) == 1)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): lease exact release MISS #{ExactReleaseMisses}: {owner} released {actor?.Info.Name} {actor?.ActorID} for {asked} but holds it for {held} (tick {world.WorldTick})");
#endif
		}

		/// <summary>Cargo, garrisons and other out-of-world units keep their lease: only a dead unit or one that changed owner ends it (UA-11).</summary>
		bool RenewGone(Actor a) => a.IsDead || a.Owner != player;

		/// <summary>UBA-CORE-02-STALE: renewals that were refused because the lease was not the one the caller meant (counted so the migration can see them).</summary>
		public int RenewRefused { get; private set; }

		/// <summary>UBA-CORE-02-STALE: new missions begun under an existing lease.</summary>
		public int Missions { get; private set; }

		bool IBotUnitLeases.TryRenewExpected(Actor actor, string owner, long expectedToken, BotLeasePurpose purpose, int durationTicks)
		{
			if (actor == null || RenewGone(actor))
				return false;

			if (table.TryRenewExpected(actor, owner, expectedToken, purpose, world.WorldTick, durationTicks))
			{
				Claims++;
				return true;
			}

			RenewRefused++;
			return false;
		}

		bool IBotUnitLeases.BeginMission(Actor actor, string owner, long expectedToken, int durationTicks, out int revision)
		{
			revision = 0;
			if (actor == null || RenewGone(actor))
				return false;

			if (!table.BeginMission(actor, owner, expectedToken, world.WorldTick, durationTicks, out revision))
			{
				RenewRefused++;
				return false;
			}

			Missions++;
			return true;
		}

		bool IBotUnitLeases.TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) =>
			((IBotUnitLeases)this).TryClaim(actor, owner, purpose, durationTicks, out _);

		bool IBotUnitLeases.TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out long token) =>
			Claim(actor, owner, purpose, durationTicks, out token, out _);

		public bool TryClaimParting(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out BotLease issued)
		{
			issued = default;
			return table.ScopedParting(owner) && Claim(actor, owner, purpose, durationTicks, out _, out issued);
		}

		bool Claim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out long token, out BotLease issued)
		{
			issued = default;
			token = 0;
			if (actor == null || IsGone(actor))
				return false;

			if (table.TryClaim(actor, owner, purpose, world.WorldTick, durationTicks, out token, out var yielded, out issued))
			{
				Claims++;

				// M2-e E2 (Idle yields): the pool's owner is told like any other holder whose unit was taken (IBotUnitLeaseLost, possibly deferred to its slot: design 02 K1).
				if (yielded is BotLease idle)
				{
					IdleYields++;
					TellPreempted(actor, idle.Owner, owner, purpose);
				}

				return true;
			}

			Denied++;
#if CAMEO_DEV_LOGGING
			var holder = table.LeaseOf(actor, world.WorldTick);
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): LC1 lease denied: {owner} wanted {actor.Info.Name} {actor.ActorID} for {purpose}; {holder?.Owner} holds it for {holder?.Purpose} since tick {holder?.AcquiredTick} (tick {world.WorldTick})");
#endif
			return false;
		}

		internal PartingBook<Actor> PartingQueue(int capacity, string owner) =>
			table.ScopedParting(owner) && table.EnforceGenerations && ((IBotUnitLeases)this).MissionCallers
				? table.Parting(capacity) : null;

		bool PartingReady() => !string.IsNullOrEmpty(player.BotType)
			&& !string.Equals(player.BotType, "classic", StringComparison.OrdinalIgnoreCase) && LifecycleOn;

		public bool ScopedParting(Actor actor, string owner) => actor != null && table.Marked(actor, owner);

		public PartingReleaseResult ReleaseExpected(Actor actor, string owner, long token, int revision) =>
			actor == null ? PartingReleaseResult.NoLease : table.ReleaseExpected(actor, owner, token, revision, world.WorldTick);

#if CAMEO_DEV_LOGGING
		// DEV receipt keys: lease_clamped, ticketless_end_refused, release_noop_nolease.
		public long LeaseClamped => table.LeaseClamped;
		public long TicketlessEndRefused => table.TicketlessEndRefused;
		public long ReleaseNoopNolease => table.ReleaseNoopNolease;
		public long ReleaseRefusedPinned => table.ReleaseRefusedPinned; // release_refused_pinned
#endif

		void IBotUnitLeases.Release(Actor actor, string owner)
		{
			if (actor == null)
				return;

			if (ScopedParting(actor, owner))
			{
				ReleaseExpected(actor, owner, 0, -1);
				return;
			}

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

		/// <summary>M2-e E2: claims that took a unit from the idle pool (the Idle lease ended with reason Taken).</summary>
		public int IdleYields { get; private set; }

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
			// UBA-CORE-02: a throwing end handler must not leave the old holders un-told after the order is out; every step runs, the first failure is raised last.
			afterDispatch = () => BotLeaseAnnounce.Run(() => table.Publish(ends), live.Count, i => TellPreempted(live[i], previous[i], owner, purpose));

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
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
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

			var transferred = table.Transfer(actor, newOwner, purpose, world.WorldTick, durationTicks);
			if (table.ScopedParting(newOwner))
				return transferred != 0;

			return true;
		}

		/// <summary>UBA-CORE-02: is this issuer's module type a migrated lane (strict leases)? Empty set = none.</summary>
		public bool IsMigratedLane(string issuer) => IsMigrated(Info.MigratedModules, issuer);

		public bool PartingOrderHelperOn => Info.PartingOrderHelper;
		public bool TransportPartingLeaseOn => Info.TransportPartingLease;
		public bool IdlePoolLeaseOn => Info.IdlePoolLease;

		AblationLatch ablateStrictTransport;
		internal bool TransportAdmissionReady => Info.EnforceAtOrderGate && table.EnforceGenerations && StaleOrderGuardOn;
		internal bool StrictTransportOrdersOn => Info.StrictTransportOrders && TransportAdmissionReady &&
			!ablateStrictTransport.Off(player, AblationIds.StrictTransportOrders);

#if CAMEO_DEV_LOGGING
		internal bool SquadShadowReady => TransportAdmissionReady &&
			!string.IsNullOrEmpty(player.BotType) && !string.Equals(player.BotType, "classic", StringComparison.OrdinalIgnoreCase) &&
			Info.EmergencyModules.Contains(nameof(SquadManagerBotModuleCA)) && ((IBotUnitLeases)this).MissionCallers && LifecycleOn;
#endif

		/// <summary>M2-d (switch McvSingleIssuer): only the MCV expansion manager may order an MCV. One flag for the order gate and the planner.</summary>
		public bool McvSingleIssuerOn => Info.McvSingleIssuer;

		// M2-d: the MCV types, the union of McvTypes over every expansion manager on this player (the manager's own list is the one source).
		// Filled once, at first use; asked only while McvSingleIssuer is on.
		HashSet<string> mcvTypes;

		/// <summary>M2-d: true when `info` is one of this player's MCV types (the expansion managers' McvTypes).</summary>
		public bool IsMcvType(ActorInfo info)
		{
			if (info == null)
				return false;

			if (mcvTypes == null)
			{
				mcvTypes = [];
				foreach (var manager in player.PlayerActor.TraitsImplementing<McvExpansionManagerBotModule>())
					mcvTypes.UnionWith(manager.Info.McvTypes);
			}

			return mcvTypes.Contains(info.Name);
		}

		/// <summary>The rule, world-free: an issuer is migrated when the set names its instance or its module type. An empty set is a cheap no.</summary>
		public static bool IsMigrated(ICollection<string> migrated, string issuer) =>
			issuer != null && migrated != null && migrated.Count > 0 && (migrated.Contains(issuer) || migrated.Contains(BotIssuer.TypeOf(issuer)));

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
			// Row off = no save data at all (as before: a loaded game starts with an empty registry).
			if (IsTraitDisabled || !LifecycleOn)
				return null;

			var leases = new List<(uint, BotLease)>();
			foreach (var (actor, lease) in table.Snapshot(world.WorldTick))
				leases.Add((actor.ActorID, lease));

			return BotLeaseSave.Encode(table.LastToken, leases).ConvertAll(n => new MiniYamlNode(n.Key, n.Value));
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			if (self.World.IsReplay || !LifecycleOn)
				return;

			var decoded = BotLeaseSave.Decode(data.Nodes.Select(n => (n.Key, n.Value.Value)));
			var saved = new List<(Actor, BotLease)>();
			foreach (var (id, lease) in decoded.Leases)
				if (BotLeaseSave.Restorable(Info.RestoredPurposes, lease) && world.GetActorById(id) is Actor actor)
					saved.Add((actor, lease));

			// Fails closed: whatever cannot be read, is not a restorable purpose, has no expiry or whose actor is gone is dropped (the module re-claims); the counter only goes up.
			RestoredLeases = table.Restore(decoded.LastToken, saved, world.WorldTick, decoded.Trusted);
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

			// UA-12 (row lease_lifecycle): a captured or dead unit loses its lease within LeaseSweepIntervalTicks ticks, not only at the prune.
			// PERF-AUDIT (b): the gone sweep walks every lease, so it runs every LeaseSweepIntervalTicks, not every tick.
			// A captured or dead unit now loses its lease within that many ticks (was: the next visit).
			if (LifecycleOn && world.WorldTick >= nextGoneSweepTick)
			{
				Gone += table.SweepGone(world.WorldTick);
				nextGoneSweepTick = world.WorldTick + LeaseSweepIntervalTicks;
			}

			if (!prune.TryFire(pruneClock))
				return;

			var (expired, gone) = table.Prune(world.WorldTick, LifecycleOn ? LifecycleGone : IsGone);
			Expired += expired;
			Gone += gone;
			if (selfAbility.Count > 0)
				selfAbility.Prune(world.WorldTick, LifecycleOn ? LifecycleGone : IsGone);

			// A1 LC1: the self-ability pass counters are part of the summary, so the line is written when only they moved.
			var summary = (table.Count, Claims, Denied, Expired, Gone, SelfAbilityPasses, SelfAbilityCapped);
			if (summary != lastSummary)
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): LC1 leases: {table.Count} held, claims {Claims}, denied {Denied}, expired {Expired}, gone {Gone}, self-ability passes {SelfAbilityPasses}, capped {SelfAbilityCapped} at tick {world.WorldTick}");
#endif
			}

			lastSummary = summary;
		}
	}

	/// <summary>UA-17 (Fable F4): the save format of the registry, world-free so tests run it. Nodes: "LastToken" and one "Lease@actorId" per live lease. UBA-CORE-02-STALE: `Revision` is NOT saved; a restored lease restarts at revision 0, which is harmless because the order queue is empty after a load (R_UBA_CORE_02_STALE_01 N2).</summary>
	public static class BotLeaseSave
	{
		public const string CounterKey = "LastToken";
		public const string LeasePrefix = "Lease@";

		public static List<(string Key, string Value)> Encode(long lastToken, IEnumerable<(uint Id, BotLease Lease)> leases)
		{
			var nodes = new List<(string, string)> { (CounterKey, lastToken.ToString(System.Globalization.CultureInfo.InvariantCulture)) };
			foreach (var (id, lease) in leases.OrderBy(l => l.Id))
				nodes.Add((LeasePrefix + id.ToString(System.Globalization.CultureInfo.InvariantCulture), BotLeaseCodec.Encode(lease)));

			return nodes;
		}

		/// <summary>
		/// Trusted = the counter node is present, readable, not negative, and no lease carries a token above it. Anything else is untrusted and the table restores no lease (it only jumps the counter).
		/// Unreadable lease nodes are skipped; the first of a duplicate actor id wins.
		/// </summary>
		public static (long LastToken, bool Trusted, List<(uint Id, BotLease Lease)> Leases) Decode(IEnumerable<(string Key, string Value)> nodes)
		{
			var ic = System.Globalization.CultureInfo.InvariantCulture;
			var counter = 0L;
			var haveCounter = false;
			var leases = new List<(uint, BotLease)>();
			var seen = new HashSet<uint>();
			foreach (var (key, value) in nodes ?? [])
			{
				if (key == CounterKey)
					haveCounter = long.TryParse(value, System.Globalization.NumberStyles.None, ic, out counter);
				else if (key != null && key.StartsWith(LeasePrefix, StringComparison.Ordinal)
					&& uint.TryParse(key.AsSpan(LeasePrefix.Length), System.Globalization.NumberStyles.None, ic, out var id)
					&& BotLeaseCodec.TryDecode(value, out var lease) && seen.Add(id))
					leases.Add((id, lease));
			}

			var trusted = haveCounter && leases.All(l => l.Item2.Token <= counter);
			return (counter, trusted, leases);
		}

		/// <summary>F2: only a purpose whose module saves its own state is brought back; the rest is dropped on load.</summary>
		public static bool Restorable(ICollection<string> purposes, BotLease lease) =>
			purposes != null && purposes.Contains(lease.Purpose.ToString());
	}

	/// <summary>After the order is dispatched: publish the lease-ended events, then tell every old holder. Every step runs even if one throws; the failures are raised once at the end (world-free, tested).</summary>
	public static class BotLeaseAnnounce
	{
		public static void Run(Action publish, int count, Action<int> tell)
		{
			List<Exception> failures = null;
			try { publish(); }
			catch (Exception e) { (failures ??= []).Add(e); }

			for (var i = 0; i < count; i++)
			{
				try { tell(i); }
				catch (Exception e) { (failures ??= []).Add(e); }
			}

			if (failures != null)
				throw new AggregateException(failures);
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
