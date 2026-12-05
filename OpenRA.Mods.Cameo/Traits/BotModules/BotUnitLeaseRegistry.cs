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
		long serial; // the last claim serial handed out (BotLease.Serial): one per new claim, kept through a same-owner renewal
		int lastGeneration;

		/// <summary>UBA-CORE-01 switch (LeaseGenerationTokens): false = generations are still issued and reported, but no release or admission is ever refused for a stale one.</summary>
		public bool EnforceGenerations { get; set; }

		/// <summary>Raised once per lease that ends (observation only: a handler must not touch the table). An event, so several subscribers (decision log, squad book) never replace one another.</summary>
		public event Action<BotLeaseEnd<TKey>> OnEnded;

		public BotLeaseTable(bool enforceGenerations = false)
		{
			EnforceGenerations = enforceGenerations;
		}

		public int Count => leases.Count;

		static bool Active(BotLease l, int now) => now < l.ExpiresTick;

		int NextGeneration() => ++lastGeneration;

		void Notify(TKey key, BotLease l, BotLeaseEndReason reason, int now) =>
			OnEnded?.Invoke(new BotLeaseEnd<TKey>(key, l.Owner, l.Generation, reason, now));

		public bool TryClaim(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks) =>
			TryClaim(key, owner, purpose, now, durationTicks, out _);

		/// <summary>
		/// A new lease gets a fresh generation. The same owner re-claiming a held lease renews it (same generation, the
		/// expiry moves) unless the purpose changes: a new mission is a new generation and the old token goes stale.
		/// </summary>
		public bool TryClaim(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks, out int generation)
		{
			var known = leases.TryGetValue(key, out var l);
			var held = known && Active(l, now);
			if (held && l.Owner != owner)
			{
				generation = 0;
				return false;
			}

			var renewal = held && l.Purpose == purpose;
			if (known && !held)
				Notify(key, l, BotLeaseEndReason.Expired, now);
			else if (held && !renewal)
				Notify(key, l, BotLeaseEndReason.Released, now);

			generation = renewal ? l.Generation : NextGeneration();
			var expires = durationTicks > 0 ? now + durationTicks : int.MaxValue;
			leases[key] = new BotLease(owner, purpose, held ? l.AcquiredTick : now, expires, held ? l.Serial : ++serial, generation);
			return true;
		}

		/// <summary>Legacy release: whatever the generation, and without a known tick (-1 in the end event). There is deliberately NO three-argument overload, so a generation can never bind to a tick by accident.</summary>
		public void Release(TKey key, string owner) => Release(key, owner, 0, -1);

		/// <summary>
		/// Ends the owner's lease. With generations enforced and a non-zero `generation`, a lease of a different generation
		/// (the key was handed on, or the owner started a new mission) stays: a late release of an old lease cannot drop a newer
		/// one. Returns true only when a lease was removed, so a duplicate release is a visible no-op and ends nothing twice.
		/// </summary>
		public bool Release(TKey key, string owner, int generation, int now)
		{
			if (!leases.TryGetValue(key, out var l) || l.Owner != owner)
				return false;

			if (EnforceGenerations && generation != 0 && l.Generation != generation)
				return false;

			leases.Remove(key);
			Notify(key, l, BotLeaseEndReason.Released, now);
			return true;
		}

		/// <summary>Take the key over whoever holds it; returns the previous active owner (null if none).</summary>
		public string Preempt(TKey key, string owner, BotLeasePurpose purpose, int now, int durationTicks)
		{
			var known = leases.TryGetValue(key, out var l);
			var previous = known && Active(l, now) ? l.Owner : null;
			if (known)
				Notify(key, l, Active(l, now) ? BotLeaseEndReason.Preempted : BotLeaseEndReason.Expired, now);

			leases[key] = new BotLease(owner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, ++serial, NextGeneration());
			return previous;
		}

		/// <summary>The negotiated handoff: re-key the lease to a new owner whoever held it (or was free). Returns the NEW generation.</summary>
		public int Transfer(TKey key, string newOwner, BotLeasePurpose purpose, int now, int durationTicks)
		{
			if (leases.TryGetValue(key, out var l))
				Notify(key, l, Active(l, now) ? BotLeaseEndReason.Transferred : BotLeaseEndReason.Expired, now);

			var generation = NextGeneration();
			leases[key] = new BotLease(newOwner, purpose, now, durationTicks > 0 ? now + durationTicks : int.MaxValue, ++serial, generation);
			return generation;
		}

		/// <summary>
		/// Order admission (UBA-CORE-01, UA-02/05/06): may `owner` send an order for this key under `generation`? Pure read.
		/// True when generations are not enforced, the key is free or its lease expired, or the caller carries no token (0, the
		/// type-scoped gate still decides). Otherwise the lease owner must be the same module type and the generation must
		/// be the lease's: a delayed order of the old owner after a handoff is refused before it is sent.
		/// </summary>
		public bool Admits(TKey key, string owner, int generation, int now)
		{
			if (!EnforceGenerations || generation == 0)
				return true;

			if (!leases.TryGetValue(key, out var l) || !Active(l, now))
				return true;

			return BotIssuer.TypeOf(l.Owner) == BotIssuer.TypeOf(owner) && l.Generation == generation;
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

		bool IBotUnitLeases.TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) =>
			((IBotUnitLeases)this).TryClaim(actor, owner, purpose, durationTicks, out _);

		bool IBotUnitLeases.TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks, out int generation)
		{
			generation = 0;
			if (actor == null || IsGone(actor))
				return false;

			if (table.TryClaim(actor, owner, purpose, world.WorldTick, durationTicks, out generation))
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
			if (actor != null)
				table.Release(actor, owner, 0, world.WorldTick);
		}

		bool IBotUnitLeases.Release(Actor actor, string owner, int generation)
		{
			if (actor == null)
				return false;

			if (table.Release(actor, owner, generation, world.WorldTick))
				return true;

			// A refused release for a stale token is counted; a plain "nothing to release" is not.
			if (table.EnforceGenerations && generation != 0 && table.LeaseOf(actor, world.WorldTick) is BotLease held &&
				held.Owner == owner && held.Generation != generation)
				StaleRefused++;

			return false;
		}

		bool IBotUnitLeases.Admits(Actor actor, string owner, int generation)
		{
			if (actor == null || table.Admits(actor, owner, generation, world.WorldTick))
				return true;

			StaleRefused++;
			return false;
		}

		int IBotUnitLeases.TransferLease(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) =>
			actor == null || IsGone(actor) ? 0 : table.Transfer(actor, newOwner, purpose, world.WorldTick, durationTicks);

		/// <summary>UBA-CORE-01: releases and orders refused for a stale generation (always 0 while LeaseGenerationTokens is off).</summary>
		public int StaleRefused { get; private set; }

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

			var previous = table.Preempt(actor, owner, purpose, world.WorldTick, durationTicks);
			Preempts++;
			if (previous != null && previous != owner)
			{
#if CAMEO_DEV_LOGGING
				Log.Write("debug", $"AI ({player.ClientIndex}): LC1 lease preempted: {owner} took {actor.Info.Name} {actor.ActorID} from {previous} for {purpose} (tick {world.WorldTick})");
#endif
				// STAGGER_DESIGN_06 7.1: a gated bot's lease-lost notice is queued to its slot; every other bot, and a
				// gated bot in its own Running phase, is notified now, exactly as before.
				var bot = ModularBot.ActiveOf(player);
				if (bot == null || !bot.TryDefer(() => LeaseLostEvent.From(actor, previous, owner, (int)purpose)))
					NotifyLeaseLost(player, actor, previous, owner, purpose);
			}

			return true;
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
