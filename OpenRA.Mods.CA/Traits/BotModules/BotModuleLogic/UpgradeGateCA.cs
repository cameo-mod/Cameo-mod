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
	/// <summary>
	/// UPGRADE-GATE-01 (ARMY_SIZE_RCA_01 cause 2; ChatGPT S2 section 7): the rule that decides whether the upgrade service may START a PAID upgrade-like item
	/// (upgrade, research, add-on, promotion with a cost). Pure: numbers in, a verdict out; no world, no random source, no clock.
	/// <para>Rules, in this order (the first failing one is the verdict):</para>
	/// <list type="number">
	/// <item>A free item (cost &lt;= 0) is never held (the UPGRADE-QUEUE-01 rule: free items always start).</item>
	/// <item>One paid item at a time: no start while another paid upgrade-like item still draws cash or its order is not yet seen in a queue.</item>
	/// <item>The army floor: the own mobile army value must be at least the learned floor. A provider that exists but has no fresh snapshot holds
	/// ("army_unmeasured"); a bot without the provider skips this rule (the verdict never depends on a missing measure).</item>
	/// <item>Affordability = spendable - commitments - protected reserve, and it must cover the item's FULL cost. Spendable is the bank now (cash plus
	/// stored resources); commitments are the unpaid cost of every item already queued in every queue; the reserve is learned. Expected income never counts.</item>
	/// </list>
	/// </summary>
	public static class UpgradeGateCA
	{
		public const string Open = "open";
		public const string OneAtATime = "one_at_a_time";
		public const string ArmyUnmeasured = "army_unmeasured";
		public const string ArmyFloor = "army_floor";
		public const string CashFloor = "cash_floor";

		/// <summary>Spendable - commitments - reserve. Negative inputs count as 0, so a bad figure can only make the result smaller, never larger. May be negative.</summary>
		public static long Affordable(long spendable, long commitments, long reserve) =>
			Math.Max(0L, spendable) - Math.Max(0L, commitments) - Math.Max(0L, reserve);

		/// <summary>The verdict for one item. <paramref name="armyApplies"/> false = no army provider (the army rule is skipped).</summary>
		public static string Verdict(int cost, int paidInFlight, bool armyApplies, bool armyMeasured, long armyValue, long armyFloor, long affordable)
		{
			if (cost <= 0)
				return Open;

			if (paidInFlight > 0)
				return OneAtATime;

			if (armyApplies)
			{
				if (!armyMeasured)
					return ArmyUnmeasured;

				if (armyValue < Math.Max(0L, armyFloor))
					return ArmyFloor;
			}

			return affordable < cost ? CashFloor : Open;
		}

		/// <summary>A paid item's order counts as outstanding until the queue shows it or <paramref name="timeoutTicks"/> passed (then it is released, not assumed done).</summary>
		public static bool OutstandingExpired(int orderedTick, int now, int timeoutTicks) => now - orderedTick > Math.Max(0, timeoutTicks);

		/// <summary>ADDON-PLACE-01: an item that waits behind a finished item at the head of its queue draws no cash until the head leaves, so it does not hold the one paid start.</summary>
		public static bool BehindFinishedHead(bool headDone, bool isHead) => headDone && !isHead;
	}
}
