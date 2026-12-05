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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>What the order gate does with one unit order (DESIGN §19.6).</summary>
	public enum BotOrderVerdict
	{
		/// <summary>No claim on the unit, or the issuer holds it.</summary>
		Allow,

		/// <summary>Another module holds the unit; the gate only watches, so the order goes through and is counted.</summary>
		Conflict,

		/// <summary>Another module holds the unit; the order is dropped.</summary>
		Refuse,

		/// <summary>An emergency order from a listed module: it takes the claim over and the old holder is told.</summary>
		Preempt,
	}

	/// <summary>
	/// The order-gate rule and its counters, free of world state so tests can drive it with plain keys. The caller (Cameo's
	/// ModularBot, the one funnel every bot module's orders pass through) supplies who issued the order, who holds the
	/// unit's lease, and whether the order came from an attack response.
	/// </summary>
	public sealed class BotOrderGate<TKey>
	{
		readonly Dictionary<TKey, (string Issuer, int Tick, bool Held)> lastIssuer = new();
		readonly Dictionary<(string Issuer, string Holder, BotOrderVerdict Verdict), int> pairs = new();
		readonly Dictionary<(string First, string Second), int> crossed = new();

		public int Refused { get; private set; }
		public int Preempted { get; private set; }
		public int Conflicts { get; private set; }
		public int Crossed { get; private set; }
		public int Unattributed { get; private set; }

		/// <summary>(issuer, holder, verdict) → orders, for the match log.</summary>
		public IReadOnlyDictionary<(string Issuer, string Holder, BotOrderVerdict Verdict), int> Pairs => pairs;

		/// <summary>(earlier issuer, later issuer) → orders that reached one unit from two modules inside the window.</summary>
		public IReadOnlyDictionary<(string First, string Second), int> CrossedPairs => crossed;

		/// <summary>
		/// The rule. `holder` is the lease owner (null = unclaimed) — always a bare type name; `issuer` the module that
		/// queued the order (null = an order queued outside a module call, never refused) — `Type@N` instanced, so
		/// ownership compares normalize through <see cref="BotIssuer.TypeOf"/>: six SquadManager instances are ONE
		/// subsystem that may pass units between its squads. An emergency is an order a listed module queued from an
		/// attack response: it preempts instead of being refused (maintainer 2026-09-30). `EmergencyModules` may name
		/// a type (`SquadManagerBotModuleCA`) or one instance (`SquadManagerBotModuleCA@2`). `strict` (UBA-CORE-02, a migrated
		/// lane) turns "no lease" into Conflict (watching) or Refuse (enforcing); an emergency from a listed module may still take the unit.
		/// </summary>
		public static BotOrderVerdict Decide(string issuer, string holder, bool enforce, bool emergency, ICollection<string> emergencyModules, bool strict = false)
		{
			// UBA-CORE-02: a MIGRATED lane (`strict`) must hold a live lease: no lease (missing, expired or gone) is no longer a free pass.
			var unleased = strict && holder == null && issuer != null;
			if (!unleased && (holder == null || issuer == null || BotIssuer.TypeOf(issuer) == BotIssuer.TypeOf(holder)))
				return BotOrderVerdict.Allow;

			if (!enforce)
				return BotOrderVerdict.Conflict;

			return emergency && emergencyModules != null &&
				(emergencyModules.Contains(issuer) || emergencyModules.Contains(BotIssuer.TypeOf(issuer)))
					? BotOrderVerdict.Preempt : BotOrderVerdict.Refuse;
		}

		/// <summary>Decide, count, and return the verdict plus whether this (issuer, holder, verdict) pair is new (log it once).</summary>
		public (BotOrderVerdict Verdict, bool FirstOfPair) Judge(string issuer, string holder, bool enforce, bool emergency,
			ICollection<string> emergencyModules, bool strict = false)
		{
			if (issuer == null)
				Unattributed++;

			var verdict = Decide(issuer, holder, enforce, emergency, emergencyModules, strict);
			switch (verdict)
			{
				case BotOrderVerdict.Allow: return (verdict, false);
				case BotOrderVerdict.Conflict: Conflicts++; break;
				case BotOrderVerdict.Refuse: Refused++; break;
				case BotOrderVerdict.Preempt: Preempted++; break;
			}

			var key = (issuer, holder, verdict);
			var n = pairs.GetValueOrDefault(key);
			pairs[key] = n + 1;
			return (verdict, n == 0);
		}

		/// <summary>
		/// Crossed orders: a unit ordered by one module and then by a different module within `window` ticks is two
		/// owners in fact — unless the earlier issuer's claim ended in between. `holder` is the unit's lease owner at
		/// this order; the earlier issuer holding the lease at ITS order and holding it no longer (squad dissolved,
		/// escort finished, the pool re-drafted the unit) is a clean hand-off, not a fight. An earlier issuer that
		/// never held the lease cannot prove a release, so it keeps the old "two issuers" signal. Returns the earlier
		/// issuer when this order crosses one (null otherwise). Call only for orders that will be issued.
		/// </summary>
		public string NoteIssued(TKey unit, string issuer, int tick, int window, string holder)
		{
			if (issuer == null || window <= 0)
				return null;

			string earlier = null;
			if (lastIssuer.TryGetValue(unit, out var last) &&
				BotIssuer.TypeOf(last.Issuer) != BotIssuer.TypeOf(issuer) &&
				tick - last.Tick <= window)
			{
				// Ownership is type-scoped: two instances of one module handing a unit off inside the
				// window is the subsystem re-drafting, not two owners fighting — invisible here, exactly
				// as it was when issuers were bare type names (AR-8). The recorded pair keeps the
				// instanced names so the log shows WHICH instances crossed.
				var released = last.Held && BotIssuer.TypeOf(holder) != BotIssuer.TypeOf(last.Issuer);
				if (!released)
				{
					earlier = last.Issuer;
					Crossed++;
					crossed[(last.Issuer, issuer)] = crossed.GetValueOrDefault((last.Issuer, issuer)) + 1;
				}
			}

			lastIssuer[unit] = (issuer, tick, BotIssuer.TypeOf(issuer) == BotIssuer.TypeOf(holder));
			return earlier;
		}

		/// <summary>Forget units that are gone, so the crossed-order table stays bounded.</summary>
		public void Prune(System.Func<TKey, bool> gone)
		{
			foreach (var k in lastIssuer.Keys.Where(gone).ToList())
				lastIssuer.Remove(k);
		}
	}

	/// <summary>How one queued order left the gate (UBA-CORE-01b).</summary>
	public enum BotDispatchResult
	{
		/// <summary>The order died at the gate (every judged member refused). Final; counted and logged, no lease changed.</summary>
		Refused,

		/// <summary>The action budget stopped it. It goes back to the queue and NOTHING was changed: no lease, no counter, no log.</summary>
		Deferred,

		/// <summary>The lease change could not be committed (token counter exhausted). Nothing was dispatched and nothing recorded as issued.</summary>
		CommitFailed,

		/// <summary>It was dispatched to the world.</summary>
		Issued,
	}

	/// <summary>
	/// UBA-CORE-01b (USER handoff section 8): the one order of operations for a queued order, world-free so a test can watch
	/// every step. evaluate WITHOUT mutating, check the action budget, revalidate the exact holder and token, commit the lease
	/// change, dispatch, notify, record. Ownership therefore never changes for an order that is only deferred, and no counter moves twice
	/// when the order is evaluated again on the next tick.
	/// </summary>
	public static class BotOrderDispatch
	{
		public static BotDispatchResult Run<TPlan>(
			System.Func<TPlan> evaluate,
			System.Func<TPlan, bool> dies,
			System.Func<TPlan, bool> holdersUnchanged,
			System.Func<bool> tryBudget,
			System.Func<TPlan, bool> commitLeases,
			System.Action<TPlan> dispatch,
			System.Action<TPlan> afterDispatch,
			System.Action<TPlan> record)
		{
			var plan = evaluate();
			if (dies(plan))
			{
				record(plan); // a refusal is final: it is counted, it changed no lease
				return BotDispatchResult.Refused;
			}

			if (!tryBudget())
				return BotDispatchResult.Deferred;

			if (!holdersUnchanged(plan))
			{
				// A holder or token moved between the judgement and now: judge again against the leases as they are.
				plan = evaluate();
				if (dies(plan))
				{
					record(plan);
					return BotDispatchResult.Refused;
				}
			}

			// The commit must SUCCEED before the order goes out: a failed takeover leaves the unit with its holder, so the order must not act.
			if (!commitLeases(plan))
				return BotDispatchResult.CommitFailed;

			dispatch(plan);

			// Notifications (lease-ended events, LeaseLost callbacks) run only now: a handler can no longer change a lease the order relies on.
			afterDispatch(plan);
			record(plan);
			return BotDispatchResult.Issued;
		}
	}
}
