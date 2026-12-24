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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	internal static class PowerBeforeDrain01ACompare
	{
		internal static bool IsRefinery(ActorInfo item, bool namedRefinery) =>
			namedRefinery || item.HasTraitInfo<RefineryInfo>();

		internal static bool Eligible(bool naval, bool allowed, bool fits) => !naval && allowed && fits;

		// Inputs are resolved rule values and a caller-proven eligibility decision.
		// Ineligible (including naval) candidates must never displace a legal one.
		internal static bool Better(bool closes, long cost, long duration, long output, string name,
			bool oldCloses, long oldCost, long oldDuration, long oldOutput, string oldName)
		{
			if (oldName == null)
				return true;

			if (closes != oldCloses)
				return closes;

			// A single plant that closes the current gap wins on price first.
			// Otherwise use power per credit, without floating-point ties or overflow.
			if (!closes)
			{
				if (cost == 0 || oldCost == 0)
				{
					if (cost != oldCost)
						return cost == 0;
				}
				else
				{
					var ratio = ((Int128)output * oldCost).CompareTo((Int128)oldOutput * cost);
					if (ratio != 0)
						return ratio > 0;
				}
			}

			if (cost != oldCost)
				return cost < oldCost;
			if (duration != oldDuration)
				return duration < oldDuration;
			return string.CompareOrdinal(name, oldName) < 0;
		}
	}
}
