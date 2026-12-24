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
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		// AIR-SCOUT-01 (rank 351): the learned ticks a scout aim is kept before the squad re-aims. Read through RefineryLearn.Resolve;
		// with no provider, or no learned value yet, the Info prior is used. The Info field is in SquadManagerBotModuleCAInfo.AirScout.cs.
		public const string ScoutAimTicksKnob = "air.scout_aim_ticks";

		IBotLearnedKnobs scoutAimKnobs;
		bool scoutAimKnobsResolved;

		// The switch row air_scout: the Info flag, armed in ai.yaml. Off = a helicopter with no frontline or target idles as before.
		AblationLatch ablateAirScout;

		internal bool AirScoutOn => Info.AirScoutOn && !ablateAirScout.Off(Player, AblationIds.AirScout);

		internal int ScoutAimTicks
		{
			get
			{
				if (!scoutAimKnobsResolved)
				{
					scoutAimKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
					scoutAimKnobsResolved = true;
				}

				return RefineryLearn.Resolve(scoutAimKnobs, ScoutAimTicksKnob, Info.ScoutAimTicks, 300, 3000);
			}
		}

		// AIR-SCOUT-01: the remembered enemy threat on a cell, through the same merged read the raid and tank-sneak rows use.
		// A scout aim never sits on a threatened cell.
		internal int RememberedThreatAt(CPos cell) => threatProviders == null ? 0 : Math.Max(0, threatProviders.MergedThreatAt(cell));

		// AIR-SCOUT-01: the public start cells (the map's start positions minus the own and allied homes). Read once at load and
		// cached by InfantryRushStarts, the same inference the tank sneak uses (no new helper).
		internal List<CPos> PublicStartCells() => InfantryRushStarts();
	}
}
