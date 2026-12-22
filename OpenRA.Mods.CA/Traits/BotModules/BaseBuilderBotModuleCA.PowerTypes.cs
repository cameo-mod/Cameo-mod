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
using System.Collections.Frozen;
using System.Linq;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA
	{
		static readonly ConditionalWeakTable<Ruleset, Lazy<FrozenSet<string>>> PowerSourcesByRules = new();

		// Construct after all PowerInfo.RulesetLoaded callbacks, including on later actors.
		// Warm once per ruleset before ticks, even when the player's guard is initially ablated.
		internal static FrozenSet<string> PowerSourcesAtLoad(Ruleset rules) =>
			PowerSourcesByRules.GetValue(rules, static r => new Lazy<FrozenSet<string>>(() =>
				r.Actors.Values.Where(item => PowerArbiter.PowerChange(item).Supply > 0)
					.Select(item => item.Name).ToFrozenSet(StringComparer.Ordinal))).Value;

		// Gross default supply only. Mixed actors remain candidates for the owner's live checks.
		internal FrozenSet<string> HardFloorPowerTypes { get; }
	}
}
