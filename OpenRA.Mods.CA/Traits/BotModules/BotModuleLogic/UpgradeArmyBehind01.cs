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

namespace OpenRA.Mods.CA.Traits
{
	// UPG-ARMY-BEHIND-01 (ARMY_SHARE_EXTRAS_01 bcb97355; Orchestrator ruling C, 12-23). In the lost build 4 games the bot bought paid upgrades with an empty bank while its army was the
	// weaker one, so the upgrade and the replacement units shared the same income. The army share target of BotLimits cannot be the test: no bot of those games reached it before its end.
	public static partial class AblationIds
	{
		public const string UpgradeArmyBehind01 = "upg_army_behind_01";
	}

	public static class UpgradeArmyBehindCA
	{
		public const string Held = "army_behind";
		public const string WaiveTime = "army_behind_time";

		/// <summary>The bank covers the whole item on top of everything that is already queued.</summary>
		public static bool BankPays(long bank, long commitments, int cost) => UpgradeGateCA.Affordable(bank, commitments, 0) >= cost;

		/// <summary>A paid item waits while the own army is behind the enemy army seen and the bank cannot pay for both. An item that unlocks something waits only when no own
		/// fighting unit is left.</summary>
		public static bool Holds(bool armyBehind, int cost, bool bankPays, bool unlocks, long ownArmy) => armyBehind && cost > 0 && !bankPays && (!unlocks || ownArmy <= 0);

		/// <summary>The earlier of two hold starts (-1 = no hold running).</summary>
		public static int Earliest(int a, int b) => a < 0 ? b : b < 0 ? a : Math.Min(a, b);

		/// <summary>Start of a visit: the start of the running hold (-1 = none). It lives as long as one of the two army reasons still holds (<paramref name="reason"/>), and it takes
		/// over a floor hold that was running until now (<paramref name="floorSince"/>, read before the floor ends it): a hold that changes its reason is one hold.</summary>
		public static int SinceAtVisit(bool reason, int behindSince, int floorSince) => reason ? Earliest(behindSince, floorSince) : -1;

		/// <summary>The verdict of one item after this leg; only an open or an army-floor verdict is touched. The floor holds a non-unlock itself and always gets the earliest start
		/// for its own exit, also when the bank pays by now, so the two limits never add up. <paramref name="waived"/>: the hold is over its limit and lets the item go on to the
		/// later legs.</summary>
		public static string Judge(string verdict, bool holds, bool unlocks, int now, int maxHold, ref int behindSince, ref int floorSince, out bool waived)
		{
			waived = false;
			if (verdict != UpgradeGateCA.Open && verdict != UpgradeGateCA.ArmyFloor)
				return verdict;

			if (holds && behindSince < 0)
				behindSince = now;

			if (verdict == UpgradeGateCA.ArmyFloor && !unlocks)
			{
				floorSince = Earliest(floorSince, behindSince);
				return verdict;
			}

			if (!holds)
				return verdict;

			waived = UpgradeArmyFloorExitCA.HoldExpired(behindSince, now, maxHold);
			return waived ? verdict : Held;
		}
	}
}
