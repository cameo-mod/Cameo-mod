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

		/// <summary>
		/// UBA-CORE-02-STALE: the issuer still holds the unit, but under another lease (token) or mission (revision) than when the order was queued. The order is dropped.
		/// Never returned by <see cref="BotOrderGate{TKey}.Decide"/>: it comes from <see cref="BotOrderStale"/>.
		/// </summary>
		Stale,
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

		/// <summary>M2-d (switch McvSingleIssuer): MCV orders refused because the issuer is not the MCV expansion manager.</summary>
		public int McvForeignRefused { get; private set; }

		/// <summary>M2-d: MCV orders with no issuer (queued outside a module call) while the switch is on. Allowed, and the DEV check expects 0.</summary>
		public int McvUnattributed { get; private set; }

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

		/// <summary>
		/// M2-d (switch McvSingleIssuer): true when an MCV order must be refused because its issuer is not the MCV expansion manager. Judged BEFORE
		/// <see cref="Decide"/>, so neither a lease the issuer holds nor an emergency lets it through. A null issuer (an order queued outside a module call)
		/// is allowed: a blind refusal could freeze an MCV, so it is counted instead (McvUnattributed). Off, or not an MCV = false.
		/// </summary>
		public static bool McvForeignIssuer(bool armed, bool subjectIsMcv, string issuer) =>
			armed && subjectIsMcv && issuer != null && BotIssuer.TypeOf(issuer) != ExpansionMcvLease.IssuerOwner;

		/// <summary>
		/// Decide, count, and return the verdict plus whether this (issuer, holder, verdict) pair is new (log it once). `mcvArmed` and `subjectIsMcv`
		/// (M2-d) apply <see cref="McvForeignIssuer"/> first, the same rule the evaluation applied; both false = exactly as before.
		/// </summary>
		public (BotOrderVerdict Verdict, bool FirstOfPair) Judge(string issuer, string holder, bool enforce, bool emergency,
			ICollection<string> emergencyModules, bool strict = false, bool mcvArmed = false, bool subjectIsMcv = false, bool transportRefused = false)
		{
			if (issuer == null)
			{
				Unattributed++;
				if (mcvArmed && subjectIsMcv)
					McvUnattributed++;
			}

			var mcvForeign = McvForeignIssuer(mcvArmed, subjectIsMcv, issuer);
			if (mcvForeign)
				McvForeignRefused++;

			var verdict = mcvForeign || transportRefused ? BotOrderVerdict.Refuse : Decide(issuer, holder, enforce, emergency, emergencyModules, strict);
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

	/// <summary>The lease an order was queued under: its token and mission revision (UBA-CORE-02-STALE).</summary>
	public readonly record struct BotLeaseStamp(long Token, int Revision);

	/// <summary>
	/// UBA-CORE-02-STALE: the stamps a queued order carries, one per unit whose lease the ISSUER held when the order was queued. World-free. Built only when the
	/// stale-order row is on, and only for units the issuer holds, so the common order allocates nothing.
	/// </summary>
	public sealed class BotOrderStamps<TKey>
	{
		readonly Dictionary<TKey, BotLeaseStamp> stamps = new();

		public int Count => stamps.Count;

		public void Add(TKey unit, BotLeaseStamp stamp) => stamps[unit] = stamp;

		public bool TryGet(TKey unit, out BotLeaseStamp stamp) => stamps.TryGetValue(unit, out stamp);
	}

	/// <summary>
	/// UBA-CORE-02-STALE: the pure rules. An order is stamped only with a lease the issuer's module TYPE holds (instances of one module are one
	/// subsystem, as in the gate). It is stale at dispatch only when the unit's lease is again held by that module type but is another lease (token) or
	/// another mission (revision). A free unit (released, expired) and a unit held by a different module are NOT judged here: the first keeps passing
	/// (a module may release right after queueing its last order), the second is the ordinary gate's verdict. A plain renewal moves neither number.
	/// </summary>
	public static class BotOrderStale
	{
		/// <summary>True when the issuer holds this lease and the order should carry its stamp.</summary>
		public static bool Captures(string issuer, BotLease? lease) =>
			issuer != null && lease is BotLease l && l.Token != 0 && BotIssuer.TypeOf(l.Owner) == BotIssuer.TypeOf(issuer);

		public static BotLeaseStamp Stamp(BotLease lease) => new(lease.Token, lease.Revision);

		/// <summary>True when the order queued under `captured` must be refused now that the unit's lease is `now`.</summary>
		public static bool IsStale(string issuer, BotLease? now, BotLeaseStamp captured) =>
			captured.Token != 0 && issuer != null && now is BotLease l &&
			BotIssuer.TypeOf(l.Owner) == BotIssuer.TypeOf(issuer) &&
			(l.Token != captured.Token || l.Revision != captured.Revision);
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
			// UBA-CORE-02-STALE (P1): the order is already out, so its receipt is recorded exactly once even when a notification throws. The exception still
			// reaches the caller (nothing is swallowed), but the order is never dispatched again and never recorded twice.
			try
			{
				afterDispatch(plan);
			}
			finally
			{
				record(plan);
			}

			return BotDispatchResult.Issued;
		}
	}
}
