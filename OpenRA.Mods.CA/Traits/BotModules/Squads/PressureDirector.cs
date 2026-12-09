#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// How a play ended (D0b N1, ChatGPT S9 R4). Unknown = not observed yet or censored by the fog: it is NEVER scored as 0 damage and never counted as a failure;
	/// the payoff learner skips it or waits for a later observation.
	/// </summary>
	public enum PressureOutcome { Unknown, Success, Failed, Retreated, Expired }

	/// <summary>
	/// The running record of one play in one game (DEV training only; no gameplay effect in D0). Every term comes from an event the seat OBSERVED.
	/// </summary>
	public sealed class PressurePayoff
	{
		public int CreditsSpent;
		public int OwnValueLost;

		/// <summary>Seen kills: harvesters, refineries, MCVs, derricks, as their cost values. Add through <see cref="PressureDamageBook"/> so one target counts once.</summary>
		public int EnemyEconDamage;

		/// <summary>Ticks a SEEN enemy army was at home or recalled while the play was underway.</summary>
		public int EnemyArmyPulledTicks;

		public int StartTick = -1;
		public int EndTick = -1;
		public string EndReason = "";
		public PressureOutcome Outcome = PressureOutcome.Unknown;

		/// <summary>damage / max(1, own value lost + credits wasted), plus the pulled-ticks term (weights are learnable, DEV). Null while the outcome is Unknown (never a 0).</summary>
		public double? Score(int creditsWasted, double pulledWeight)
		{
			if (Outcome == PressureOutcome.Unknown)
				return null;

			var denominator = Math.Max(1, (long)OwnValueLost + Math.Max(0, creditsWasted));
			return (double)EnemyEconDamage / denominator + Math.Max(0, pulledWeight) * EnemyArmyPulledTicks / 1000.0;
		}
	}

	/// <summary>D0b N4: one enemy-economy kill is counted once, for the first play that was seen to cause it (a second play, or a repeat event, adds nothing).</summary>
	public sealed class PressureDamageBook
	{
		readonly Dictionary<uint, string> credited = new();

		public int Count => credited.Count;

		public string CreditedTo(uint targetId) => credited.TryGetValue(targetId, out var id) ? id : null;

		/// <summary>Adds <paramref name="value"/> to the payoff the first time the target is credited; returns the value added (0 for a repeat or a non-positive value).</summary>
		public int Credit(uint targetId, string playId, int value, PressurePayoff payoff)
		{
			if (value <= 0 || payoff == null || credited.ContainsKey(targetId))
				return 0;

			credited[targetId] = playId;
			payoff.EnemyEconDamage += value;
			return value;
		}
	}

	/// <summary>
	/// PRESSURE-02 D0 pure rules: the ONE early-pressure budget (the director only GRANTS; it does not command units). Free = Total - the sum of the grants
	/// that are still held; a grant returns to Free when its play is Done. Never negative; one grant per play id at a time.
	/// </summary>
	public sealed class PressureLedger
	{
		readonly Dictionary<string, int> held = new();

		public int Total { get; private set; }

		public int Free => Math.Max(0, Total - Held);

		public int Held
		{
			get
			{
				var sum = 0;
				foreach (var kv in held)
					sum += kv.Value;
				return sum;
			}
		}

		public int GrantOf(string id) => held.TryGetValue(id, out var v) ? v : 0;

		public void SetTotal(int total) => Total = Math.Max(0, total);

		/// <summary>Grants min(wanted, free) to a play that holds nothing yet. Returns the grant (0 = nothing wanted, nothing free, or already holding).</summary>
		public int Grant(string id, int wanted)
		{
			if (wanted <= 0 || held.ContainsKey(id))
				return 0;

			var give = Math.Min(wanted, Free);
			if (give <= 0)
				return 0;

			held[id] = give;
			return give;
		}

		/// <summary>The play gave back its grant (it ended, or its start was refused). Returns what it held.</summary>
		public int Release(string id)
		{
			if (!held.Remove(id, out var v))
				return 0;

			return v;
		}
	}

	public static class PressureDirectorRules
	{
		/// <summary>The director asks a play only while it is Idle and enabled; Forming and Underway plays get Tick, Done plays nothing.</summary>
		public static bool AsksForBudget(PressurePhase phase, bool enabled) => enabled && phase == PressurePhase.Idle;

		public static bool Ticks(PressurePhase phase, bool enabled) => enabled && phase is PressurePhase.Forming or PressurePhase.Underway;

		/// <summary>The grant returns to the ledger the scan a play is Done (or Idle again after a refused start).</summary>
		public static bool ReleasesGrant(PressurePhase phase) => phase is PressurePhase.Done or PressurePhase.Idle;
	}

	/// <summary>
	/// D0b N2 / D0c R1 (USER 12-09 "middle ground"): ONE shared military allocation. The seat's army value is divided between protection (what the defence NEEDS now,
	/// not what its squads hold), the main wave (its reserve) and early pressure. The pressure budget is the learned percent of the whole pool (not of what is left),
	/// capped at what is left, with a learned floor above 0 so the opening (no army yet) still funds the first play. The floor is NEW-PRODUCTION credits, not a claim
	/// on existing units: when the floor binds, Protection + Main + Pressure can exceed the army value by the part of the floor above what is left, and a play's
	/// units are still claimed only from the idle pool (N3). R1: the floor YIELDS to a live home threat; when protection needs the whole army the floor is 0 for that
	/// tick, so the main army and the defence come first. The budget is in credits; units already in play are inside the army value.
	/// </summary>
	public static class MilitaryAllocation
	{
		/// <summary>Main = what is left after protection and the whole pressure budget. WaveMain (D0c-5) = what is left after protection and only the UNIT-backed part of the budget (the floor is new-production credits, not a claim on units): the value the main wave may count.</summary>
		public readonly record struct Split(long Protection, long Main, int Pressure, long WaveMain);

		public static Split Divide(long armyValue, long protectionNeed, long mainReserve, int pressurePct, int floor, int cap)
		{
			var pool = Math.Max(0, armyValue);
			var need = Math.Max(0, protectionNeed);
			var protection = Math.Min(pool, need);
			var rest = pool - protection;
			var available = rest - Math.Min(rest, Math.Max(0, mainReserve));
			var share = Math.Min(available, pool * Math.Max(0, pressurePct) / 100);

			// R1: protection that needs the whole army (a live home threat) leaves nothing for the floor either.
			var floorNow = need > 0 && need >= pool ? 0 : Math.Max(0, floor);
			var pressure = (int)Math.Min(Math.Max(0, cap), Math.Max(floorNow, Math.Min(share, int.MaxValue)));
			var unitBacked = Math.Min(pressure, Math.Max(0, share));
			return new Split(protection, Math.Max(0, rest - pressure), pressure, Math.Max(0, rest - unitBacked));
		}

		/// <summary>The value the main wave may count from the idle pool while a pressure grant is held: at most the main share of the split (never negative).</summary>
		public static long WaveValue(long poolValue, long main) => Math.Max(0, Math.Min(poolValue, main));

		/// <summary>Credits earned per minute (1500 ticks) over a window; 0 for an empty window. The IncomeEstimate of the play view.</summary>
		public static int IncomePerMinute(long earnedDelta, int elapsedTicks) =>
			elapsedTicks <= 0 || earnedDelta <= 0 ? 0 : (int)Math.Min(int.MaxValue, earnedDelta * 1500 / elapsedTicks);
	}
}
