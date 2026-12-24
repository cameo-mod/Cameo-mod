#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
	// MCV-PROMO-GATE-01 (PT1217_USER_VS_BOT_01 section 7 row 7; Orchestrator rulings 12-18 Q1 = A, Q2 as proposed). MCV half: an EXPANSION MCV (a
	// construction yard stands; the no-yard rebuild stays immediate) starts only when the mobile army is at or above the learned army floor
	// (ub.upg_army_floor, shared with the upgrade gate) AND a factory is spare: a second enabled producer of the MCV, or the only producer has a place free.
	// Promotion half: (1) items that spend a player point (the point is taken when the item FINISHES) are ordered only while the points exceed the point
	// items already queued or ordered; the old service saw an empty serial queue as one free slot on every visit and ordered three unlocks on three ticks
	// with one point, and the engine cancelled two of them at the finish (RCA of game c03a278f). (2) Ruling A: an unlock is admitted only while a producer
	// of a unit it unlocks stands (derived from Buildable prerequisites and queues at load, no type list), and the unlock whose units the army mix weights
	// most goes first. Decay-or-exit for both halves: after the learned max hold (ub.mcv_gate_max_hold) the held item may start. Integers only.
	public static partial class AblationIds
	{
		public const string McvPromoGate01 = "mcv_promo_gate_01";
	}

	public static class McvPromoGateCA
	{
		public const string MaxHoldKnob = "ub.mcv_gate_max_hold";
		public const int MinMaxHold = 750;
		public const int MaxMaxHold = 18000;

		public enum Verdict { Open, Exit, Held }

		/// <summary>A factory is spare for an MCV: two or more enabled producers can build it, or the only one has a place free (an empty queue, or a top-up slot).</summary>
		public static bool SurplusFactory(int producers, bool onlyProducerFree) => producers >= 2 || (producers == 1 && onlyProducerFree);

		/// <summary>The army leg: no army provider = no hold (as the upgrade gate); a provider without a usable snapshot holds; else army value at or above the floor.</summary>
		public static bool ArmyAtFloor(bool providerApplies, bool measured, long armyValue, int floor) =>
			!providerApplies || (measured && armyValue >= Math.Max(0, floor));

		/// <summary>The expansion MCV verdict: open when both legs pass; else held, until it has been held <paramref name="maxHold"/> ticks (exit: one MCV may start).</summary>
		public static Verdict Admit(bool armyAtFloor, bool surplusFactory, int heldSince, int now, int maxHold)
		{
			if (armyAtFloor && surplusFactory)
				return Verdict.Open;

			return heldSince >= 0 && now - heldSince >= Math.Max(0, maxHold) ? Verdict.Exit : Verdict.Held;
		}

		/// <summary>The points still free for new point items: the points held minus the point items already queued or ordered (each takes its point at the finish).</summary>
		public static int PointBudget(int points, int committed) => Math.Max(0, points - Math.Max(0, committed));

		/// <summary>A Buildable prerequisite as a key of the unlock index: "~x" counts as x; a "!x" negation unlocks nothing (null).</summary>
		public static string PrerequisiteKey(string prerequisite)
		{
			if (string.IsNullOrEmpty(prerequisite))
				return null;

			var key = prerequisite.TrimStart('~');
			return key.Length == 0 || key[0] == '!' ? null : key;
		}

		/// <summary>
		/// Ruling A: an unlock is open while a producer of a unit it unlocks stands. An unlock that unlocks no buildable unit cannot be judged and is open.
		/// Otherwise held, until it has been held <paramref name="maxHold"/> ticks (exit: it may start).
		/// </summary>
		public static Verdict UnlockAdmit(bool unlocksUnits, bool producerStands, int heldSince, int now, int maxHold) =>
			Admit(true, !unlocksUnits || producerStands, heldSince, now, maxHold);

		/// <summary>The hold clock: it starts at the first held verdict and ends once an MCV has started at or after its start.</summary>
		public static int HeldSince(int heldSince, int lastMcvStartTick, int now, bool held)
		{
			if (heldSince >= 0 && lastMcvStartTick >= heldSince)
				heldSince = -1;

			return held && heldSince < 0 ? now : heldSince;
		}
	}
}
