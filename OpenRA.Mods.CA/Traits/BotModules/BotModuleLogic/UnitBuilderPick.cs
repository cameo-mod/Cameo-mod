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
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// R16-12: the one rule for handing a unit-production request to a builder (Engineer, Scout and the squad manager use it). Every IBotRequestUnitProduction on the player actor
	/// is a candidate, including the UnitBuilder modules of other bot types that are disabled: a disabled module never ticks, so a request put there is never served.
	/// A builder is picked only when it is proven to serve the item: enabled, a queue of its own builds it, and no zero unit limit (the PermanentlyInvalidBuildRequest tests).
	/// An implementer this helper cannot inspect is not proven and is never picked.
	/// </summary>
	public static class UnitBuilderPick
	{
		/// <summary>The pure rule. Static for tests.</summary>
		public static bool Serves(bool enabled, IEnumerable<string> builderQueues, IEnumerable<string> itemQueues, bool limitedToZero) =>
			enabled && !limitedToZero && builderQueues != null && itemQueues != null && itemQueues.Any(q => builderQueues.Contains(q));

		public static bool Enabled(IBotRequestUnitProduction builder) => builder is not IDisabledTrait { IsTraitDisabled: true };

		public static bool Serves(IBotRequestUnitProduction builder, ActorInfo item)
		{
			if (builder is not UnitBuilderBotModuleCA unitBuilder || item == null)
				return false;

			var limitedToZero = unitBuilder.Info.UnitLimits != null && unitBuilder.Info.UnitLimits.TryGetValue(item.Name, out var limit) && limit <= 0;
			return item.TraitInfos<BuildableInfo>().Any(b => Serves(!unitBuilder.IsTraitDisabled, unitBuilder.Info.UnitQueues, b.Queue, limitedToZero));
		}

		/// <summary>The first builder proven to serve <paramref name="item"/>, or null (also for a null list or item).</summary>
		public static IBotRequestUnitProduction First(IEnumerable<IBotRequestUnitProduction> builders, ActorInfo item) =>
			builders?.FirstOrDefault(b => Serves(b, item));
	}
}
