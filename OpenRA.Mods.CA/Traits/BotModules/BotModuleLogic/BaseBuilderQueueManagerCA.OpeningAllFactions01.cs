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

namespace OpenRA.Mods.CA.Traits
{
	// OPENING-ALL-FACTIONS-01: the ban as a new-start hold. Ref2Holds asks it, so every admission path that offers a building passes it.
	partial class BaseBuilderQueueManagerCA
	{
		int openingBanRefineryTick = -1;
		bool openingBanRefineryStartable;

		bool OpeningBanHolds(ActorInfo info)
		{
			var b = baseBuilder.Info;
			if (b.PowerTypes.Contains(info.Name) || b.RefineryTypes.Contains(info.Name) || !baseBuilder.OpeningAllFactionsArmed)
				return false;

			var ban = baseBuilder.OpeningBan;
			if (ban.HoldsBarracks(b.BarracksTypes.Contains(info.Name)))
				return true;

			return ban.AtRefineryTurn && ban.HoldsForRefinery(world.WorldTick, OpeningBanRefineryStartable(), OpeningBanDefenceUnderThreat(info));
		}

		// A defence (ground or anti-air) while the base is threatened: the same fog-honest test as the guard release (ShouldReleaseDefenders).
		bool OpeningBanDefenceUnderThreat(ActorInfo info)
		{
			if (!baseBuilder.Info.AntiAirTypes.Contains(info.Name) && !IsGroundDefence(info))
				return false;

			p1PredictionProviders ??= player.PlayerActor.TraitsImplementing<IBotThreatPredictionProvider>().ToArray();
			return p1PredictionProviders.Any(p => p.PerceivedBaseThreat || p.PredictedThreats.Count > 0);
		}

		// Once a tick: the refinery is offered by some building queue of the module and is not banned for lack of space.
		bool OpeningBanRefineryStartable()
		{
			if (openingBanRefineryTick == world.WorldTick)
				return openingBanRefineryStartable;

			openingBanRefineryTick = world.WorldTick;
			openingBanRefineryStartable = false;
			foreach (var name in baseBuilder.Info.RefineryTypes)
			{
				if (!NoSpaceBanned(name) && Ref2BuildableInAnyQueue(name))
				{
					openingBanRefineryStartable = true;
					break;
				}
			}

			return openingBanRefineryStartable;
		}
	}
}
