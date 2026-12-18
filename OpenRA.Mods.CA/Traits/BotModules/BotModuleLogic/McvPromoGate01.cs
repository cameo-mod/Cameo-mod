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
	// (ub.upg_army_floor, shared with the upgrade gate) AND a factory is spare: a second enabled producer of the MCV, or the only producer's queue is empty.
	// Decay-or-exit: after the learned max hold (ub.mcv_gate_max_hold) one expansion MCV may start. Integers only.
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

		/// <summary>A factory is spare for an MCV: two or more enabled producers can build it, or the only one has nothing queued.</summary>
		public static bool SurplusFactory(int producers, bool onlyProducerIdle) => producers >= 2 || (producers == 1 && onlyProducerIdle);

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

		/// <summary>The hold clock: it starts at the first held verdict and ends once an MCV has started at or after its start.</summary>
		public static int HeldSince(int heldSince, int lastMcvStartTick, int now, bool held)
		{
			if (heldSince >= 0 && lastMcvStartTick >= heldSince)
				heldSince = -1;

			return held && heldSince < 0 ? now : heldSince;
		}
	}
}
