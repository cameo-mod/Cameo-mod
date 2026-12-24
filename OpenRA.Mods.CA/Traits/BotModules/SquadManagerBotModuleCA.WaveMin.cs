#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Globalization;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	// WAVE-MIN-01 (USER rule, 2026-11-23): the attack-wave launch gate. Only CreateAttackForce (moving out to attack the enemy) asks it;
	// base defence (ProtectOwn), DEFEND-ALLY responses, harvester retaliation, scouts and ENGDROP form their squads elsewhere and never do.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateWaveMin;

		/// <summary>WAVE-MIN-01 is on for this bot: the Info switch and the DEV ablation row (row off = the old launch path).</summary>
		bool WaveMinActive => Info.WaveMinEnabled && !ablateWaveMin.Off(Player, AblationIds.WaveMin);

		(int Units, int Value) WaveMinBars()
		{
			var (units, value) = WaveMinTierBars();

			// ARMY-BLOB-01 F1e E2 (wave_bar_value_aware): the unit bar follows the eligible roster's value and is frozen per order generation; every WAVE-MIN reader comes through here.
			// ATTACK-NET-PUBLISH-01: an order published on a lift keeps the join floor as its unit bar until it has pushed (join, arrival bar, timeout); the value bar stays. After the push every later group reads the plain bars.
			if (AttackNetLifted)
				return (AttackNetCA.LiftedUnits(units, Info.TeamLeadJoinMinUnits, true), value);

			return (WaveBarValueAwareOn ? WaveBarUnits(units, value) : units, value);
		}

		/// <summary>The tier's WAVE-MIN bars (difficulty line raised by the personality floor), before F1e E2. In a 1v1 the learned start bar scales the line (ATTACK-BAR-LEARNED-01).</summary>
		(int Units, int Value) WaveMinTierBars() => WaveMinScaledBars(WaveStartPermille());

		(int Units, int Value) WaveMinScaledBars(int permille)
		{
			var limits = botLimits?.Info;
			return (WaveMinCA.Effective(WaveStartBar.Units(limits?.WaveMinUnits ?? -1, permille), Info.WaveMinUnits),
				WaveMinCA.Effective(WaveStartBar.Value(limits?.WaveMinValue ?? -1, permille), Info.WaveMinValue));
		}

		/// <summary>True when the idle pool is below the tier's wave minimum, so the wave stays at home (the pool keeps growing meanwhile).</summary>
		bool WaveBelowMinimum()
		{
			if (!WaveMinActive)
				return false;

			var (minUnits, minValue) = WaveMinBars();
			if (!WaveMinCA.Limits(minUnits, minValue))
				return false;

			long value = 0;
			foreach (var u in unitsHangingAroundTheBase)
				value += UnitValue(u.Actor);

			// PRESSURE-02 D0c (Orchestrator condition): while a pressure play holds a grant the wave counts only the main share of the one split, so the budget and the wave never count one unit twice.
			value = PressureWaveValue(value);

			// TEAM-LEAD-01: the leader's tier applies to the combined team blob (this pool unchanged while the feature is off or the bot is no leader).
			var (poolUnits, poolValue) = TeamLeadLaunchPool(unitsHangingAroundTheBase.Count, value);
			return !WaveMinCA.Passes(poolUnits, poolValue, minUnits, minValue);
		}

		/// <summary>DEV launch record: pool units, summed cost, the bars and the roles. Null (nothing built) unless the DEV log is on.</summary>
		string WaveLaunchSummary()
		{
			if (!(WaveMinActive || WaveMixActive) || !DiagnosticSinkEnabled)
				return null;

			var (minUnits, minValue) = WaveMinActive ? WaveMinBars() : (0, 0);
			var roles = UnitRoles;
			var summary = WaveMinCA.RoleSummary(unitsHangingAroundTheBase.Select(u => roles?.PrimaryRoleOf(u.Actor.Info.Name)));
			return string.Create(CultureInfo.InvariantCulture,
				$"units={unitsHangingAroundTheBase.Count};value={unitsHangingAroundTheBase.Sum(u => (long)UnitValue(u.Actor))};min={minUnits}/{minValue};roles={summary}");
		}
	}
}
