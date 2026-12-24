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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// UNIT-FOCUS-KEEP-TYPES-01: a soft extra roll weight for the types the bot has put money into. One learned value, at most half as much again.
	/// Pure arithmetic: no game state, no random draw, and no candidate leaves the pool.
	/// </summary>
	public static class KeepTypesCA
	{
		public const string Knob = "ub.keep_types_pct";
		public const int PriorPct = 120;
		public const int MinPct = 100;
		public const int MaxPct = 150;

		/// <summary>The money in a type against the most money in any type of the pool, per mille.</summary>
		public static int Share(long value, long best) => value <= 0 || best <= 0 ? 0 : (int)(Math.Min(value, best) * 1000 / best);

		/// <summary>
		/// The weight percent of every candidate. A held type gets its share of the learned extra. A candidate that answers the seen enemy better than a held type
		/// gets at least the extra of that held type, and a best answer (or anti-air against seen aircraft) gets the full extra of the pool,
		/// so a better counter never has a lower percent than a worse one. The percent only: the roll rounds down and has its own floor and cap. Equal grades = nobody is a counter.
		/// </summary>
		public static void Fill(IReadOnlyList<int> shares, IReadOnlyList<long> grades, IReadOnlyList<bool> answersAir, int keepPct, List<int> result)
		{
			result.Clear();
			var extra = Math.Clamp(keepPct, MinPct, MaxPct) - 100;
			var top = 0;
			var best = long.MinValue;
			var worst = long.MaxValue;
			for (var i = 0; i < shares.Count; i++)
			{
				top = Math.Max(top, shares[i]);
				best = Math.Max(best, grades[i]);
				worst = Math.Min(worst, grades[i]);
			}

			for (var i = 0; i < shares.Count; i++)
			{
				var share = shares[i];
				if (answersAir[i] || (best > worst && grades[i] == best))
					share = top;
				else
					for (var j = 0; j < shares.Count; j++)
						if (grades[j] < grades[i])
							share = Math.Max(share, answersAir[j] ? top : shares[j]);

				result.Add(100 + extra * share / 1000);
			}
		}
	}

	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateKeepTypes;

		/// <summary>UNIT-FOCUS-KEEP-TYPES-01 (needs the unit roll and the visit census): the row is on and not ablated.</summary>
		bool KeepTypesOn => UnitRollOn && CensusOn && Info.UnitKeepTypes && !ablateKeepTypes.Off(player, AblationIds.UnitKeepTypes01);

		readonly List<long> keepOwned = [];
		readonly List<long> keepGrades = [];
		readonly List<bool> keepAnswersAir = [];
		readonly List<int> keepShares = [];
		readonly List<int> keepPcts = [];

		// The price of the finished paid upgrades that improve a type; read again only when another upgrade is done.
		readonly Dictionary<string, long> keepUpgrades = new(StringComparer.Ordinal);
		int keepUpgradesDone = -1;

		void RefreshKeepUpgrades()
		{
			if (UpgradeRoles == null || keepUpgradesDone == upgradeDone.DoneCount)
				return;

			keepUpgradesDone = upgradeDone.DoneCount;
			keepUpgrades.Clear();
			foreach (var name in upgradeDone.DoneNames)
			{
				if (!world.Map.Rules.Actors.TryGetValue(name, out var upgrade))
					continue;

				var price = upgrade.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				if (price <= 0)
					continue;

				// The links of an upgrade are ordered by unit name, so one unit with two effects counts once.
				string last = null;
				foreach (var link in UpgradeRoles.Users(name))
				{
					var unit = link.Unit.Name;
					if (unit == last || link.Effect == UpgradeEffect.Unlock || !link.Unit.Beneficiary || !UpgradeValueCA.Applies(link))
						continue;

					last = unit;
					keepUpgrades[unit] = keepUpgrades.GetValueOrDefault(unit) + price;
				}
			}
		}

		// Called after the counter weights are final. Only the biases change; the pool, the counter weights and the one random draw stay as they are.
		void ApplyKeepTypes(ProductionQueue queue, List<ActorInfo> pool, IBotUnitRoles roles, int[] biases, int[] counterPcts, CounterMixRead counter)
		{
			var keep = RefineryLearn.Resolve(rollKnobs, KeepTypesCA.Knob, KeepTypesCA.PriorPct, KeepTypesCA.MinPct, KeepTypesCA.MaxPct);
			if (keep <= KeepTypesCA.MinPct || pool.Count < 2)
				return;

			RefreshKeepUpgrades();
			keepOwned.Clear();
			keepGrades.Clear();
			keepAnswersAir.Clear();
			keepShares.Clear();
			long mostOwned = 0, mostUpgraded = 0;
			var census = Census();
			var seenAir = counter.Fresh && counters.CounterMixSeenAir;
			for (var i = 0; i < pool.Count; i++)
			{
				var candidate = pool[i];
				var owned = (long)census.AliveInWorld(candidate.Name) * Math.Max(0, Cost(queue, candidate));
				keepOwned.Add(owned);
				mostOwned = Math.Max(mostOwned, owned);
				mostUpgraded = Math.Max(mostUpgraded, keepUpgrades.GetValueOrDefault(candidate.Name));
				keepGrades.Add(counter.Fresh ? counterMixGrades[i] : counterPcts[i]);
				keepAnswersAir.Add(seenAir && KeepAnswersAir(candidate.Name, roles));
			}

			for (var i = 0; i < pool.Count; i++)
				keepShares.Add(Math.Max(KeepTypesCA.Share(keepOwned[i], mostOwned),
					KeepTypesCA.Share(keepUpgrades.GetValueOrDefault(pool[i].Name), mostUpgraded)));

			KeepTypesCA.Fill(keepShares, keepGrades, keepAnswersAir, keep, keepPcts);
			for (var i = 0; i < pool.Count; i++)
				biases[i] = UnitRoll.MulPct(biases[i], keepPcts[i]);

			KeepTypesRow(queue, pool, keep, counter.Fresh);
		}

		bool KeepAnswersAir(string name, IBotUnitRoles roles) =>
			Info.AirToAirUnits.Contains(name) || roles?.PrimaryRoleOf(name) == BotUnitRole.AntiAir
				|| (roles?.ActorRoles.TryGetValue(name, out var tags) == true && tags.Contains(BotUnitRole.AntiAir));

#if CAMEO_DEV_LOGGING
		readonly Dictionary<string, int> keepTypesLogAt = new(StringComparer.Ordinal);
#endif

		// ub_keep_types (DEV, record only), at most one unit_roll.csv row per queue type per 250 ticks: tick,seat,ub_keep_types,,queue,learned percent;counter seen;then per type name:owned value:upgrade value:percent
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void KeepTypesRow(ProductionQueue queue, List<ActorInfo> pool, int keep, bool counterSeen)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;

			var type = queue.Info.Type;
			if (keepTypesLogAt.TryGetValue(type, out var last) && world.WorldTick - last < 250)
				return;

			keepTypesLogAt[type] = world.WorldTick;
			var parts = new List<string>(pool.Count);
			for (var i = 0; i < pool.Count; i++)
				parts.Add($"{pool[i].Name}:{keepOwned[i]}:{keepUpgrades.GetValueOrDefault(pool[i].Name)}:{keepPcts[i]}");

			RollLog($"{world.WorldTick},{Array.IndexOf(world.Players, player)},ub_keep_types,,{type},{keep};seen={(counterSeen ? 1 : 0)};{string.Join("|", parts)}");
#endif
		}
	}

	public static partial class AblationIds
	{
		public const string UnitKeepTypes01 = "unit_keep_types_01";
	}
}
