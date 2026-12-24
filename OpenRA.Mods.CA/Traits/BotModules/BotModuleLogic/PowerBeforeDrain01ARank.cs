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
using System.Collections.Frozen;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.CA.Traits
{
	internal static class PowerBeforeDrain01ARank
	{
		sealed class Data
		{
			internal FrozenDictionary<string, int> Rank;
#if CAMEO_DEV_LOGGING
			internal string[] Limits;
#endif
		}

		static readonly ConditionalWeakTable<Ruleset, Lazy<Data>> ByRules = new();

		static Data Build(Ruleset rules)
		{
			var plants = rules.Actors.Values.Where(a => a.HasTraitInfo<BuildingInfo>())
				.Select(a => (Actor: a, Power: PowerArbiter.PowerChange(a)))
				.Where(x => x.Power.Supply > x.Power.Demand && x.Actor.HasTraitInfo<BuildableInfo>())
				.ToArray();
			var data = new Data
			{
				Rank = plants.Where(x => x.Actor.HasTraitInfo<ValuedInfo>())
					.Select(x => (x.Actor, x.Power, Cost: x.Actor.TraitInfo<ValuedInfo>().Cost))
					.Where(x => x.Cost >= 0)
					.OrderByDescending(x => x.Cost == 0 ? decimal.MaxValue : (decimal)(x.Power.Supply - x.Power.Demand) / x.Cost)
					.ThenBy(x => x.Actor.Name, StringComparer.Ordinal)
					.Select((x, i) => (x.Actor.Name, Rank: i))
					.ToFrozenDictionary(x => x.Name, x => x.Rank, StringComparer.Ordinal)
			};
#if CAMEO_DEV_LOGGING
			data.Limits = plants.OrderBy(x => x.Actor.Name, StringComparer.Ordinal).Select(x =>
				$"POWER-BEFORE-DRAIN-01A plant={x.Actor.Name} limits=" + string.Join(";", x.Actor.TraitInfos<BuildableInfo>()
					.Select(b => $"{string.Join(",", b.Queue.OrderBy(q => q, StringComparer.Ordinal))}:{b.BuildLimit}"))).ToArray();
#endif
			return data;
		}

		static Data ForRules(Ruleset rules) => ByRules.GetValue(rules, static r => new Lazy<Data>(() => Build(r))).Value;
		internal static FrozenDictionary<string, int> AtLoad(Ruleset rules) => ForRules(rules).Rank;

#if CAMEO_DEV_LOGGING
		static readonly ConditionalWeakTable<World, object> Logged = new();
		internal static void LogLimits(World world, Ruleset rules)
		{
			if (world == null || !Game.IsHost || world.Type != WorldType.Regular || world.IsReplay || !CameoTelemetry.Enabled(world))
				return;

			lock (Logged)
			{
				if (Logged.TryGetValue(world, out _))
					return;

				Logged.Add(world, new object());
			}

			foreach (var row in ForRules(rules).Limits)
				Log.Write("debug", row);
		}
#endif
	}
}
