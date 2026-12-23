#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PRESSURE-03 (USER playtest 12-09: no early pressure). (a) the raid cap floor, (b) the raid target outside the own base. Owner: Sonnet.
	// Both are off in code, armed in ai.yaml, and ablated by the row pressure_03. The pure rules are RaidPackage.CapFloor and RaidPackage.InsideBase.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablatePressure03;

		const string PressureRaidFloorKnob = "pd.raid_floor_units";
		const string PressureBaseRadiusKnob = "pd.base_radius_cells";

		internal bool PressureEarly03On => Info.PressureEarly03 && !ablatePressure03.Off(Player, AblationIds.Pressure03);

		int PressureEarlyKnob(string key, int prior, int min, int max)
		{
			if (!pressureKnobsSearched)
			{
				pressureKnobsSearched = true;
				pressureKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			return RefineryLearn.Resolve(pressureKnobs, key, prior, min, max);
		}

		/// <summary>(a) The lowest value the raid cap may take; 0 with the row off (the cap is then the percent share alone).</summary>
		long RaidCapFloorValue(int cheapest)
		{
			if (!PressureEarly03On)
				return 0;

			return RaidPackage.CapFloor(cheapest, PressureEarlyKnob(PressureRaidFloorKnob, Info.PressureRaidFloorUnits, 1, 6));
		}

		/// <summary>
		/// (b) The target the squad has just been given lies inside the own base and is not an enemy that is seen there: a raid goes outside. Fog-honest: only the
		/// observed or remembered enemy exempts a target, nothing is read from an enemy actor that is not seen.
		/// </summary>
		bool RaidTargetInOwnBase(SquadCA squad)
		{
			if (!PressureEarly03On)
				return false;

			var target = squad.Target;
			if (target.Type == TargetType.Invalid)
				return false;

			if (target.Type == TargetType.Actor && target.Actor != null && !target.Actor.IsDead && !BotTeam.SameTeam(Player, target.Actor.Owner)
				&& !target.Actor.Owner.NonCombatant && TargetObserved(target.Actor))
				return false;

			if (target.Type == TargetType.FrozenActor && target.FrozenActor != null && target.FrozenActor.Owner != null && !BotTeam.SameTeam(Player, target.FrozenActor.Owner)
				&& !target.FrozenActor.Owner.NonCombatant)
				return false;

			// No base known yet (the default cell): nothing is "inside the base".
			if (initialBaseCenter == default)
				return false;

			var radius = PressureEarlyKnob(PressureBaseRadiusKnob, Info.PressureBaseRadiusCells, 6, 30);
			var cell = World.Map.CellContaining(target.CenterPosition);
			return RaidPackage.InsideBase((cell - initialBaseCenter).LengthSquared, radius);
		}

		/// <summary>(b) A tier pick that lies inside the own base is dropped (the squad's target is cleared) so the next tier is tried; a raid never walks around its own base.</summary>
		bool RejectOwnBaseRaidTarget(SquadCA squad, TargetTier tier)
		{
			if (!RaidTargetInOwnBase(squad))
				return false;

#if CAMEO_DEV_LOGGING
			DiagnosticSquadEvent(squad, "target_pick_own_base", reason: tier.ToString());
#endif
			squad.Target = Target.Invalid;
			squad.HuntCell = null;
			return true;
		}
	}
}
