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
	// UPG-ARMY-BEHIND-01 (row upg_army_behind_01): the glue of UpgradeArmyBehindCA, one more leg of the upgrade gate. The army test is the one of MCV-ONLY-FACTORY-01 (SeenArmyBehind),
	// the longest hold is the learned ub.upg_army_floor_max_hold of the army floor. Fog honest: with no enemy army seen nothing waits.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateUpgradeArmyBehind;
		bool UpgradeArmyBehindOn => switchesActive && Info.UpgradeArmyBehind && !ablateUpgradeArmyBehind.Off(player, AblationIds.UpgradeArmyBehind01);

		// The facts of the current visit, and the tick a paid item was first held while the army is behind (-1 = no hold running). The floor's own clock restarts whenever the army
		// is back at the floor, so it cannot measure this hold alone; the two hand their start over (UpgradeArmyBehindCA).
		bool upgradeArmyBehindNow;
		long upgradeArmyBehindPeak;
		int upgradeArmyBehindSince = -1;

		/// <summary>Start of a visit: is the own army behind? The hold ends when the army is neither behind (caught up, or no enemy army seen any more) nor held by the floor.</summary>
		void UpgradeArmyBehindBegin(int floorSince)
		{
			upgradeArmyBehindPeak = 0;
			upgradeArmyBehindNow = UpgradeArmyBehindOn && SeenArmyBehind(out upgradeArmyBehindPeak);
			var atFloor = !upgradeGateArmyApplies || (upgradeGateArmyMeasured && upgradeGateArmyValue >= Math.Max(0, upgradeGateArmyFloor));
			upgradeArmyBehindSince = UpgradeArmyBehindCA.SinceAtVisit(UpgradeArmyBehindOn && (upgradeArmyBehindNow || !atFloor), upgradeArmyBehindSince, floorSince);
		}

		/// <summary>The verdict after this leg. Asked before the exits of the army floor, because an unlock passes the floor there. Every other refusal stays as it is.</summary>
		string UpgradeArmyBehindHold(string verdict, string name, int cost, bool unlocks)
		{
			var pays = UpgradeArmyBehindCA.BankPays(upgradeGateSpendable, upgradeGateCommitments, cost);
			var holds = UpgradeArmyBehindCA.Holds(upgradeArmyBehindNow, cost, pays, unlocks, outmatchOwn);
			verdict = UpgradeArmyBehindCA.Judge(verdict, holds, unlocks, world.WorldTick, upgradeArmyFloorMaxHold, ref upgradeArmyBehindSince, ref upgradeArmyFloorHeldSince,
				out var waived);

			// One paid start past the hold; the start restarts the clock (UpgradeGateStarted) and is noted with this reason.
			if (waived)
				upgradeArmyFloorWaivers[name] = UpgradeArmyBehindCA.WaiveTime;

			return verdict;
		}
	}
}
