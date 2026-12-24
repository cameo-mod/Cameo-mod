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
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PROD-FIX-02 D (research 13 A7; Orchestrator 12-14 "the upgrade army floor needs a decay/exit, and capability-unlocking upgrades valued by what they unlock";
	// row upg_army_floor_exit_01). The UPGRADE-GATE-01 army floor (learned ub.upg_army_floor, prior 3000) could hold every paid upgrade for the whole game.
	// With the row on: (1) a paid item held by the floor for longer than the learned ub.upg_army_floor_max_hold (rank 331, prior 4500 ticks) gets ONE paid start
	// past the floor, then the timer restarts; (2) an item that unlocks something (it provides a prerequisite some unit, building or support power needs) is never
	// held by the floor. Both are derived from the rules at load: no type list. The one-at-a-time rule, the unmeasured-army rule and the cash leg stay.
	// Row off = the floor as before.
	public static partial class AblationIds
	{
		public const string UpgradeArmyFloorExit01 = "upg_army_floor_exit_01";
	}

	public static class UpgradeArmyFloorExitCA
	{
		public const string WaiveTime = "army_floor_time";
		public const string WaiveUnlock = "army_floor_unlock";

		/// <summary>The floor has held a paid item since <paramref name="heldSince"/> (-1 = no hold running) for at least <paramref name="maxHold"/> ticks.</summary>
		public static bool HoldExpired(int heldSince, int now, int maxHold) => heldSince >= 0 && now - heldSince >= Math.Max(0, maxHold);

		/// <summary>A prerequisite token as a requirement: "~x" counts as x; "!x" (x must be absent) is no requirement, so providing x unlocks nothing.</summary>
		public static string RequiredToken(string prerequisite)
		{
			if (string.IsNullOrEmpty(prerequisite) || prerequisite[0] == '!')
				return null;

			return prerequisite[0] == '~' ? prerequisite[1..] : prerequisite;
		}

		/// <summary>Whether an item that provides <paramref name="provided"/> unlocks something: one provided token is in the required set.</summary>
		public static bool Unlocks(IEnumerable<string> provided, ISet<string> required) => provided != null && required != null && provided.Any(required.Contains);
	}

	public partial class UnitBuilderBotModuleCA
	{
		const int UpgradeArmyFloorMaxHoldMin = 750;
		const int UpgradeArmyFloorMaxHoldMax = 18000;

		AblationLatch ablateUpgradeArmyFloorExit;
		bool UpgradeArmyFloorExitOn => switchesActive && Info.UpgradeArmyFloorExit && !ablateUpgradeArmyFloorExit.Off(player, AblationIds.UpgradeArmyFloorExit01);

		// The tick the floor first held a paid item (-1 = no hold running), the learned limit, and the waivers given in the current visit (item -> reason).
		int upgradeArmyFloorHeldSince = -1;
		int upgradeArmyFloorMaxHold;
		readonly Dictionary<string, string> upgradeArmyFloorWaivers = new(StringComparer.Ordinal);

		// The prerequisite tokens some unit, building or support power needs (rules, built once), and the per-item answer.
		HashSet<string> upgradeUnlockRequired;
		readonly Dictionary<string, bool> upgradeUnlocks = new(StringComparer.Ordinal);

		/// <summary>The required tokens: every Buildable prerequisite of an actor that the upgrade service does not serve (a unit or a building, not the next upgrade
		/// of a chain), and every support-power prerequisite. Built once from the rules, at module creation (Created; the lazy path is only a fallback).</summary>
		HashSet<string> UpgradeUnlockRequired()
		{
			if (upgradeUnlockRequired != null)
				return upgradeUnlockRequired;

			upgradeUnlockRequired = new HashSet<string>(StringComparer.Ordinal);
			foreach (var actor in world.Map.Rules.Actors.Values)
			{
				foreach (var buildable in actor.TraitInfos<BuildableInfo>())
				{
					if (buildable.Queue.All(q => Array.IndexOf(Info.UpgradeServiceQueues, q) >= 0))
						continue;

					foreach (var p in buildable.Prerequisites)
						if (UpgradeArmyFloorExitCA.RequiredToken(p) is string token)
							upgradeUnlockRequired.Add(token);
				}

				foreach (var power in actor.TraitInfos<SupportPowerInfo>())
					foreach (var level in power.Prerequisites.Values)
						foreach (var p in level)
							if (UpgradeArmyFloorExitCA.RequiredToken(p) is string token)
								upgradeUnlockRequired.Add(token);
			}

			return upgradeUnlockRequired;
		}

		/// <summary>Whether the served item unlocks something (its tech-tree prerequisites are needed elsewhere). Cached per name; unknown type = false.</summary>
		bool UpgradeUnlocks(string name)
		{
			if (upgradeUnlocks.TryGetValue(name, out var unlocks))
				return unlocks;

			unlocks = world.Map.Rules.Actors.TryGetValue(name, out var info) && UpgradeArmyFloorExitCA.Unlocks(
				info.TraitInfos<ITechTreePrerequisiteInfo>().SelectMany(p => p.Prerequisites(info)), UpgradeUnlockRequired());
			upgradeUnlocks[name] = unlocks;
			return unlocks;
		}

		/// <summary>DOCTRINE-FINISH-01: the same answer for the base builder.</summary>
		internal bool TierUnlocks(string name) => UpgradeUnlocks(name);

		/// <summary>The army-floor verdict of a paid item, after the exit: an unlock or an expired hold passes the floor (the later legs still apply).</summary>
		string UpgradeArmyFloorExit(string verdict, string name, int cost)
		{
			if (verdict != UpgradeGateCA.ArmyFloor || !UpgradeArmyFloorExitOn)
				return verdict;

			if (upgradeArmyFloorHeldSince < 0)
				upgradeArmyFloorHeldSince = world.WorldTick;

			var waiver = UpgradeUnlocks(name) ? UpgradeArmyFloorExitCA.WaiveUnlock
				: UpgradeArmyFloorExitCA.HoldExpired(upgradeArmyFloorHeldSince, world.WorldTick, upgradeArmyFloorMaxHold) ? UpgradeArmyFloorExitCA.WaiveTime
				: null;
			if (waiver == null)
				return verdict;

			upgradeArmyFloorWaivers.TryAdd(name, waiver); // a reason the army-behind leg noted in this visit stays
			return UpgradeGateCA.Verdict(cost, upgradeGatePaidInFlight, false, false, 0, 0, upgradeGateAffordable);
		}

		/// <summary>Start of a visit: the learned limit (re-read with the floors), and a hold timer that ends when the army is back at the floor.</summary>
		void UpgradeArmyFloorExitBegin(bool knobsRead)
		{
			upgradeArmyFloorWaivers.Clear();
			if (knobsRead)
				upgradeArmyFloorMaxHold = RefineryLearn.Resolve(upgradeGateKnobs, "ub.upg_army_floor_max_hold", Info.UpgradeArmyFloorMaxHoldTicks,
					UpgradeArmyFloorMaxHoldMin, UpgradeArmyFloorMaxHoldMax);

			if (upgradeGateArmyMeasured && upgradeGateArmyValue >= Math.Max(0, upgradeGateArmyFloor))
				upgradeArmyFloorHeldSince = -1;
		}

		/// <summary>A paid start went out: the hold timer restarts (a waived start is the ONE start the expired hold allowed). Returns the waiver reason, or null.</summary>
		string UpgradeArmyFloorExitStarted(string name)
		{
			upgradeArmyFloorHeldSince = -1;
			return upgradeArmyFloorWaivers.TryGetValue(name, out var waiver) ? waiver : null;
		}
	}
}
