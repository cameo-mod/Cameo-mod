#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion


using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal readonly record struct BuildRoleReadContext(int RefreshTick, string Personality, OpenRA.Player Target, string Faction, string Style);

	// One cache per own bot seat. Keys are fixed by the rules-derived category map.
	internal sealed class BuildRoleWeights
	{
		readonly Dictionary<string, int> weights = new(5, StringComparer.Ordinal);
		BuildRoleReadContext context;

		internal static string KnobFor(string category) => category switch
		{
			BuildOrderCategory.Refinery => "build_role.eco",
			BuildOrderCategory.Barracks or BuildOrderCategory.Factory or BuildOrderCategory.Production => "build_role.production",
			BuildOrderCategory.Tech => "build_role.tech",
			BuildOrderCategory.Defence => "build_role.defence",
			BuildOrderCategory.Superweapon => "build_role.superweapon",
			_ => null
		};

		internal int Resolve(IBotLearnedKnobs reader, BuildRoleReadContext current, string key)
		{
			if (context != current)
			{
				Clear();
				context = current;
			}

			if (!weights.TryGetValue(key, out var weight))
			{
				weight = reader.TryResolvePermille(key, out var value) ? Math.Clamp(value, 700, 1400) : BuildOrderKnob.Neutral;
				weights.Add(key, weight);
			}

			return weight;
		}

		internal void Clear() => weights.Clear();
	}
}
