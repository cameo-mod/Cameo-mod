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
			OnEnded?.Invoke(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, reason, now));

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
			var held = known && Active(l, now);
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
			leases[key] = new BotLease(owner, purpose, renewal ? l.AcquiredTick : now, expires, token, renewal ? l.Revision : 0);

			// STORE FIRST, then notify (Sol #2): a handler that reenters the table sees the successor and its changes are not overwritten.
			if (known && !held)
				Notify(key, l, BotLeaseEndReason.Expired, now);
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
				Notify(key, l, BotLeaseEndReason.Released, -1);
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
			Notify(key, l, BotLeaseEndReason.Released, now);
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
			previous = known && Active(l, now) ? l.Owner : null;
			leases[key] = new BotLease(owner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, NextToken());
			if (known)
				Notify(key, l, Active(l, now) ? BotLeaseEndReason.Preempted : BotLeaseEndReason.Expired, now);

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
				previous[i] = known && Active(l, now) ? l.Owner : null;
				leases[keys[i]] = new BotLease(owner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, NextToken());
				if (known)
					list.Add(new BotLeaseEnd<TKey>(keys[i], l.Owner, l.Generation, Active(l, now) ? BotLeaseEndReason.Preempted : BotLeaseEndReason.Expired, now));
			}

			return true;
		}

		/// <summary>Raises the ended events collected by <see cref="TryPreemptAll(IReadOnlyList{TKey},string,BotLeasePurpose,int,int,out string[],out IReadOnlyList{BotLeaseEnd{TKey}})"/>.</summary>
		public void Publish(IReadOnlyList<BotLeaseEnd<TKey>> ends)
		{
			foreach (var end in ends)
				OnEnded?.Invoke(end);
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
				Notify(key, l, Active(l, now) ? BotLeaseEndReason.Transferred : BotLeaseEndReason.Expired, now);

			return token;
		}

		/// <summary>
		/// TOKEN-REQUIRED handoff (R_LEASE_MERGE_01 #1), atomic: the lease moves to `newOwner` only while the CURRENT active lease is
		/// `expectedOwner`'s and, with tokens enforced, `expectedToken` is its current token (0 never matches). A free or expired
		/// key is refused: a transfer hands a lease over, it does not create one. Returns the NEW token, or 0 when refused.
		/// </summary>
		public long Transfer(TKey key, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int now, int durationTicks)
		{
			if (!leases.TryGetValue(key, out var l) || !Active(l, now) || l.Owner != expectedOwner)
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

			if (!leases.TryGetValue(key, out var l) || !Active(l, now))
				return true;

			return BotIssuer.TypeOf(l.Owner) == BotIssuer.TypeOf(owner) && l.Token == token;
		}

		/// <summary>
		/// UBA-CORE-02-STALE RENEW-EXACT: the expiry of the lease `owner` holds for `purpose` under `expectedToken` moves; token, revision and acquired
		/// tick stay. Refused (nothing changes) when the key is free or expired, held by another owner or for another purpose, or the token is not the
		/// current one (0 never matches). Unlike <see cref="TryClaim(TKey,string,BotLeasePurpose,int,int,out long)"/> it never creates a lease.
		/// </summary>
		public bool TryRenewExpected(TKey key, string owner, long expectedToken, BotLeasePurpose purpose, int now, int durationTicks)
		{
			if (expectedToken == 0 || !leases.TryGetValue(key, out var l) || !Active(l, now) || l.Owner != owner || l.Purpose != purpose || l.Token != expectedToken)
				return false;

			leases[key] = l with { ExpiresTick = durationTicks > 0 ? now + durationTicks : int.MaxValue };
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
			if (expectedToken == 0 || !leases.TryGetValue(key, out var l) || !Active(l, now) || l.Owner != owner || l.Token != expectedToken || l.Revision == int.MaxValue)
				return false;

			revision = l.Revision + 1;
			leases[key] = l with { Revision = revision, ExpiresTick = durationTicks > 0 ? now + durationTicks : int.MaxValue };
			return true;
		}

		public bool IsClaimedByOther(TKey key, string owner, int now) =>
			leases.TryGetValue(key, out var l) && Active(l, now) && l.Owner != owner;

		public BotLease? LeaseOf(TKey key, int now) =>
			leases.TryGetValue(key, out var l) && Active(l, now) ? l : null;

		/// <summary>Drops expired leases and those whose key is gone; returns (expired, gone).</summary>
		public (int Expired, int Gone) Prune(int now, Func<TKey, bool> gone)
		{
			var expired = 0;
			var dead = 0;
			foreach (var (key, l) in leases.ToList())
			{
				if (gone(key))
				{
					leases.Remove(key);
					Notify(key, l, BotLeaseEndReason.Gone, now);
					dead++;
				}
				else if (!Active(l, now))
				{
					leases.Remove(key);
					Notify(key, l, BotLeaseEndReason.Expired, now);
					expired++;
				}
			}

			return (expired, dead);
		}

		public IEnumerable<(TKey Key, BotLease Lease)> ActiveLeases(int now) =>
			leases.Where(kv => Active(kv.Value, now)).Select(kv => (kv.Key, kv.Value));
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

		[Desc("Modules whose orders from an attack response (an emergency) take a claimed unit over instead of being",
			"refused; the old holder is told (IBotUnitLeaseLost).")]
		public readonly HashSet<string> EmergencyModules = ["SquadManagerBotModuleCA"];

		[Desc("Ticks an emergency keeps a preempted unit before the lease expires (its module may renew it).")]
		public readonly int EmergencyLeaseTicks = 500;

		[Desc("Two different modules ordering one unit within this many ticks count as a crossed order. 0 disables.")]
		public readonly int CrossedOrderWindowTicks = 100;

		public override object Create(ActorInitializer init) { return new BotUnitLeaseRegistry(init.Self, this); }
	}

	public class BotUnitLeaseRegistry : ConditionalTrait<BotUnitLeaseRegistryInfo>, IBotUnitLeases, IBotTick
	{
		readonly World world;
		readonly OpenRA.Player player;
		readonly BotLeaseTable<Actor> table;
		BotPeriod prune; // STAGGER-06 D006: call-counted F1 K=PruneIntervalTicks (frozen across a disabled gap)
		bool pruneSeeded;
		AblationLatch ablateTokens;
		AblationLatch ablateStale;
		bool staleReady;
		bool staleOn;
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
			table = new BotLeaseTable<Actor>();
			prune = BotPeriod.F1(world.WorldTick, 0, Info.PruneIntervalTicks);
		}

		bool IsGone(Actor a) => a.IsDead || !a.IsInWorld || a.Owner != player;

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
				table.Publish(ends);
				for (var i = 0; i < live.Count; i++)
					TellPreempted(live[i], previous[i], owner, purpose);
			};

			return true;
		}

		void TellPreempted(Actor actor, string previous, string owner, BotLeasePurpose purpose)
		{
			if (previous == null || previous == owner)
				return;

#if CAMEO_DEV_LOGGING
			Log.Write("debug", $"AI ({player.ClientIndex}): LC1 lease preempted: {owner} took {actor.Info.Name} {actor.ActorID} from {previous} for {purpose} (tick {world.WorldTick})");
#endif
			// STAGGER_DESIGN_06 7.1: a gated bot's lease-lost notice is queued to its slot; every other bot, and a
			// gated bot in its own Running phase, is notified now, exactly as before.
			var bot = ModularBot.ActiveOf(player);
			if (bot == null || !bot.TryDefer(() => LeaseLostEvent.From(actor, previous, owner, (int)purpose)))
				NotifyLeaseLost(player, actor, previous, owner, purpose);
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
}
