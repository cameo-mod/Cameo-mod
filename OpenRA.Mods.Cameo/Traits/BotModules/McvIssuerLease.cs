#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// M2-d 3a (switch McvSingleIssuer): the rules of the MCV's unit lease the planner holds under the manager's name (ExpansionMcvLease.IssuerOwner),
	/// so the manager's orders get Allow from the ordinary gate verdict. Pure, no world. The three numbers are lifetime budgets tied to the order drain
	/// (Fable conditions C3 and C4), not behaviour values: they decide how long a lease outlives the order queue, never where an MCV goes.
	/// </summary>
	public static class McvIssuerLease
	{
		/// <summary>Budget (C3): the lease lasts this many MCV guard intervals (AggTeamMcvGuardIntervalTicks) past an armed ask.</summary>
		public const int LeaseIntervals = 4;

		/// <summary>
		/// Budget (C3): the gate judges an order when it drains, up to 24 ticks after it was queued (a full MaxQueuedOrders queue at quotient 5,
		/// the Engineer PartingLeaseTicks precedent), so the lease must outlive the manager's largest scan interval by this much.
		/// </summary>
		public const int DrainSlackTicks = 25;

		/// <summary>Budget (C4): the parting lease. A lease the planner ends is cut to this length, so the last queued order still drains under it.</summary>
		public const int PartingTicks = 25;

		/// <summary>The manager's largest gap between two asks: its first scan is drawn from [ScanForNewMcvInterval, 2 x ScanForNewMcvInterval).</summary>
		public static int LargestScanTicks(int scanForNewMcvInterval) => 2 * Math.Max(0, scanForNewMcvInterval);

		/// <summary>
		/// The lease length: LeaseIntervals x the guard interval (the plan's 4 x AggTeamMcvGuardIntervalTicks), never shorter than the manager's largest
		/// scan interval + DrainSlackTicks (C3 pin), whatever the guard interval resolves to inside its Range. A guard interval of 0 (MCV-SAFE off) = the floor.
		/// </summary>
		public static int Ticks(int guardIntervalTicks, int largestScanTicks) =>
			Math.Max(LeaseIntervals * Math.Max(0, guardIntervalTicks), Math.Max(0, largestScanTicks) + DrainSlackTicks);

		/// <summary>
		/// C1 (lease to book): the live MCV's lease is lost when another owner or another purpose holds it. No lease (expired: the manager asks only
		/// idle MCVs, so a lease lapses on a long drive) is not lost, and neither is a newer lease of the same owner (the expansion demand shares it).
		/// </summary>
		public static bool Lost(BotLease? lease) =>
			lease is BotLease l && (BotIssuer.TypeOf(l.Owner) != ExpansionMcvLease.IssuerOwner || l.Purpose != BotLeasePurpose.McvExpansion);

		/// <summary>
		/// M2 (Fable engine review): a revoke is worth it only when the next answer differs from the open plan: another kind, another cell, or no plan.
		/// An unknown open plan counts as different. The waypoints do not count (the same site by another road is no reason to stop).
		/// </summary>
		public static bool Differs(BotMcvPlan? open, in BotMcvPlan next) =>
			open is not BotMcvPlan o || o.Kind != next.Kind || o.Cell != next.Cell;
	}

	/// <summary>
	/// M2-d 3a: the planner's per-MCV single-issuer state, one entry per MCV asked while the switch is on: the lease token it holds, the open plan
	/// (from the Ordered receipt), the Via of the current ask and the revoke flag. Pure, no world; empty while the switch is off.
	/// </summary>
	public sealed class McvIssuerBook
	{
		sealed class Entry
		{
			public long Token;
			public BotMcvPlan? Open;
			public ImmutableArray<CPos> Via = ImmutableArray<CPos>.Empty;
			public bool Revoke;
		}

		readonly Dictionary<uint, Entry> entries = new();

		public int Count => entries.Count;

		Entry Get(uint id)
		{
			if (!entries.TryGetValue(id, out var e))
				entries[id] = e = new Entry();

			return e;
		}

		public bool Has(uint id) => entries.ContainsKey(id);

		/// <summary>Records the token of the lease the planner now holds (0 = none: a refused claim still keeps the entry, so the sweep watches the MCV).</summary>
		public void Hold(uint id, long token) => Get(id).Token = token;

		public long Token(uint id) => entries.TryGetValue(id, out var e) ? e.Token : 0;

		/// <summary>Forgets the held token and returns it (0 = none), so the caller ends that exact lease in the same call.</summary>
		public long ForgetToken(uint id)
		{
			if (!entries.TryGetValue(id, out var e))
				return 0;

			var token = e.Token;
			e.Token = 0;
			return token;
		}

		public void SetVia(uint id, ImmutableArray<CPos> via) => Get(id).Via = via.IsDefault ? ImmutableArray<CPos>.Empty : via;

		public ImmutableArray<CPos> Via(uint id) => entries.TryGetValue(id, out var e) ? e.Via : ImmutableArray<CPos>.Empty;

		public void ClearVia(uint id)
		{
			if (entries.TryGetValue(id, out var e))
				e.Via = ImmutableArray<CPos>.Empty;
		}

		public BotMcvPlan? Open(uint id) => entries.TryGetValue(id, out var e) ? e.Open : null;

		/// <summary>P2: the en-route guard aborted this MCV's trip; the manager learns it from <see cref="TakeRevoke"/>.</summary>
		public void Flag(uint id) => Get(id).Revoke = true;

		public bool Flagged(uint id) => entries.TryGetValue(id, out var e) && e.Revoke;

		/// <summary>True once per flag: the flag is consumed by the read.</summary>
		public bool TakeRevoke(uint id)
		{
			if (!entries.TryGetValue(id, out var e) || !e.Revoke)
				return false;

			e.Revoke = false;
			return true;
		}

		/// <summary>
		/// A receipt from the manager. Any receipt clears the revoke flag; Ordered opens the plan, every other outcome closes it. True = the MCV is gone
		/// (Deployed or Lost): the caller ends the lease (a parting lease, C4) and drops the entry. Revoked keeps the lease: the manager's Stop drains under it.
		/// </summary>
		public bool Receipt(uint id, in BotMcvPlan plan, BotMcvPlanOutcome outcome)
		{
			var e = Get(id);
			e.Revoke = false;
			e.Open = outcome == BotMcvPlanOutcome.Ordered ? (BotMcvPlan?)plan : null;
			return outcome == BotMcvPlanOutcome.Deployed || outcome == BotMcvPlanOutcome.Lost;
		}

		/// <summary>M1: everything of this MCV ends, whatever the last receipt said.</summary>
		public void Drop(uint id) => entries.Remove(id);

		/// <summary>The ids with an entry, into a reused list (the sweep drops while it walks).</summary>
		public void CopyIds(List<uint> into)
		{
			into.Clear();
			into.AddRange(entries.Keys);
		}
	}
}
