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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TECH-UPGRADE-01: a paid item is started only where a producer can tick it.
	public partial class UnitBuilderBotModuleCA
	{
		// the queue types an own enabled, unpaused producer serves; read once per service visit, at the first classic queue
		HashSet<string> upgradeTickableTypes;

		/// <summary>Whether the queue's head item can tick now. The engine holds it while every producer of its type is paused: a classic queue reads
		/// the owner's producers anywhere, a building's own queue reads that building's.</summary>
		bool UpgradeQueueRunnable(ProductionQueue queue)
		{
			var type = queue.Info.Type;
			if (queue is not (ClassicProductionQueue or ClassicParallelProductionQueue))
				return queue.Actor.TraitsImplementing<Production>().Any(p => !p.IsTraitPaused && p.Info.Produces.Contains(type));

			upgradeTickableTypes ??= world.ActorsWithTrait<Production>()
				.Where(p => p.Actor.Owner == player && !p.Trait.IsTraitDisabled && !p.Trait.IsTraitPaused)
				.SelectMany(p => p.Trait.Info.Produces)
				.ToHashSet();

			return upgradeTickableTypes.Contains(type);
		}
	}
}
