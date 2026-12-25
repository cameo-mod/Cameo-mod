#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// GENERALS-BOT-REFINERY-01: the power condition of the refinery rule. A faction without any power plant has none to wait for.
	public static class PowerPlantGateCA
	{
		/// <summary>
		/// A plant stands, or one of the standing own yards belongs to a faction that has no plant at all (<paramref name="noPlantYards"/>).
		/// It never asks what can be built now: a lost yard, low power or a missing prerequisite leaves the condition open.
		/// </summary>
		public static bool Met(int plants, IEnumerable<string> ownYards, FrozenSet<string> noPlantYards) =>
			plants > 0 || (noPlantYards.Count > 0 && ownYards.Any(noPlantYards.Contains));
	}

	public partial class BaseBuilderBotModuleCA
	{
		/// <summary>The one power condition of the refinery rule and of its first-service budget.</summary>
		public bool PowerPlantConditionMet() => PowerPlantGateCA.Met(AIUtils.CountActorByCommonName(powerBuildings),
			ConstructionYardBuildings.Actors.Where(a => !a.IsDead).Select(a => a.Info.Name), Info.NoPlantYardTypes);

		/// <summary>This builder ordered <paramref name="name"/>, and no queue shows it yet. For another module of the same bot that also buys buildings.</summary>
		public bool StartOnItsWay(string name)
		{
			RefreshStarts();
			return startLedger.OnItsWay(name);
		}

		/// <summary>Another module of this bot ordered a refinery: this builder starts none until the order shows in its queue, where the ordinary count sees it.</summary>
		public void NoteOuterRefineryStart(ProductionQueue queue, ActorInfo info, Order order)
		{
			if (!Info.RefineryTypes.Contains(info.Name))
				return;

			startLedger.Reserve(order, queue, StartKey(info), world.WorldTick, outer: true);
			startLedger.Resolve(order, true, world.WorldTick);
		}
	}
}
