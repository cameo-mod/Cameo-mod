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
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class UpgradeValueCA
	{
		public static int Weight(int role, int effect) =>
			(int)Math.Clamp((long)Math.Clamp(role, 250, 4000) * Math.Clamp(effect, 250, 4000) / 1000, 250, 4000);

		public static bool Applies(UpgradeRoleIndexCA.Link link) =>
			link.Unit.Armed || link.Effect is not (UpgradeEffect.Firepower or UpgradeEffect.Range or UpgradeEffect.Reload);

		public static bool Present(UpgradeRoleIndexCA.User unit, int owned, int queued) =>
			unit.Beneficiary && (owned > 0 || queued > 0);

		public static bool CombatRole(UpgradeRoleIndexCA.Link link) =>
			link.Unit.Role is not (UpgradeRole.Harvester or UpgradeRole.Building) &&
			link.Unit.Beneficiary && Applies(link);

		public static bool CanOpen(bool combatRole, bool anyUser, bool armedOrSupport) =>
			combatRole ? armedOrSupport : anyUser;

		// Null retains legacy admission for genuinely unknown items. A known link
		// with no eligible beneficiary is different, even when it cannot be priced.
		public static long? WithUsers(long score, bool known, bool tier, bool userPresent) =>
			!known ? null : tier || userPresent ? Math.Max(1L, score) : 0L;

		// Unlock horizon is at least one unit, even before an army exists.
		public static long Planned(int cost, int share, long total, bool producerPlanned, long horizon = 0) =>
			producerPlanned && cost > 0 && share > 0 && total > 0 ? Math.Max(1L, Math.Clamp(horizon, cost, int.MaxValue) * share / total) : 0;

		public static long Benefit(UpgradeRoleIndexCA.Link link, long held, long queued, long plan, int weight, int situation)
		{
			if (!Applies(link) || (link.Effect != UpgradeEffect.Unlock && held + queued <= 0))
				return 0;
			var credits = Math.Clamp(held + queued + plan, 0, int.MaxValue);
			return credits * Math.Clamp(link.Percent, 0, 10000) * weight / 1000 * situation / 1000;
		}

		public static long Score(long benefit, int cost, long ticks, int yaml) =>
			benefit <= 0 ? 0 : Math.Max(1L, Math.Min(benefit, 1000000000000L) * Math.Clamp(yaml, 1, 10000) * 100 /
				Math.Max(1L, cost + ticks));
	}

	public partial class UnitBuilderBotModuleCA
	{
		static readonly string[] UpgradeWeightKeys =
		[
			"ub.upg_role_infantry",
			"ub.upg_role_vehicle",
			"ub.upg_role_air",
			"ub.upg_role_naval",
			"ub.upg_role_defence",
			"ub.upg_role_harvester",
			"ub.upg_role_building",
			"ub.upg_effect_firepower",
			"ub.upg_effect_armour",
			"ub.upg_effect_range",
			"ub.upg_effect_speed",
			"ub.upg_effect_reload",
			"ub.upg_effect_cost",
			"ub.upg_effect_time",
			"ub.upg_effect_ability",
			"ub.upg_effect_unlock",
		];

		readonly int[] upgradeWeights = new int[UpgradeWeightKeys.Length];
		readonly Dictionary<string, int> upgradeQueued = new(StringComparer.Ordinal);
		readonly HashSet<string> upgradeFuture = new(StringComparer.Ordinal);
		readonly HashSet<string> upgradeExisting = new(StringComparer.Ordinal);
		long upgradeArmy;
		long upgradeBuildings;
		long planUnits;
		long planBuildings;
		bool upgradeFighting;
		bool upgradeLosses;
		bool upgradeAir;

		void UpgradeValueBegin()
		{
			_ = Census();
			if (planUnits == 0)
			{
				planUnits = Math.Max(1L, Info.UnitsToBuild?.Values.Sum(v => Math.Max(0L, v)) ?? 0L);
				planBuildings = Math.Max(1L, baseBuilder?.Info.BuildingFractions?.Values.Sum(v => Math.Max(0L, v)) ?? 0L);
			}

			upgradeQueued.Clear();
			upgradeFuture.Clear();
			upgradeExisting.Clear();
			Array.Clear(upgradeWeights);
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				if (pair.Actor.Owner != player)
					continue;

				upgradeExisting.Add(pair.Trait.Info.Type);
				foreach (var item in pair.Trait.AllQueued())
				{
					upgradeQueued.TryGetValue(item.Item, out var count);
					upgradeQueued[item.Item] = count + 1;
					foreach (var queue in UpgradeRoles.Produces(item.Item))
						upgradeFuture.Add(queue);
				}
			}

			var stats = player.PlayerActor.TraitOrDefault<PlayerStatistics>();
			upgradeArmy = stats?.ArmyValue ?? 0;
			upgradeBuildings = 0;
			foreach (var building in censusAssets.Of(OwnAssetClass.Building))
				if (building.IsInWorld && !building.IsDead)
					upgradeBuildings += Math.Max(0, building.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
			upgradeLosses = stats != null && stats.DeathsCost > stats.ArmyValue;
			upgradeFighting = player.PlayerActor.TraitsImplementing<IBotThreatAnalysis>().Any(t => t.HasActiveThreat());
			upgradeAir = ObservedThreats && EnemyAirThreatCountNow(false) > 0;
		}

		int UpgradeWeight(int i)
		{
			if (upgradeWeights[i] == 0)
				upgradeWeights[i] = RefineryLearn.Resolve(upgradeGateKnobs, UpgradeWeightKeys[i], 1000, 250, 4000);
			return upgradeWeights[i];
		}

		long UpgradePlan(UpgradeRoleIndexCA.Link link)
		{
			if (link.Effect != UpgradeEffect.Unlock)
				return 0;
			var unit = link.Unit;
			var building = unit.Role is UpgradeRole.Building or UpgradeRole.Defence;
			IReadOnlyDictionary<string, int> shares = building ? baseBuilder?.Info.BuildingFractions : Info.UnitsToBuild;
			if (shares == null || !shares.TryGetValue(unit.Name, out var share) || share <= 0)
				return 0;

			foreach (var q in unit.Queues)
				if (upgradeFuture.Contains(q) || upgradeExisting.Contains(q))
					return UpgradeValueCA.Planned(unit.Cost, share, building ? planBuildings : planUnits, true, building ? upgradeBuildings : upgradeArmy);

			return 0;
		}

		void UpgradeScore(List<UpgradeServiceCA.Candidate> candidates, List<ActorInfo> infos)
		{
			for (var i = 0; i < candidates.Count; i++)
			{
				var candidate = candidates[i];
				if (candidate.Cost <= 0 || infos[i].HasTraitInfo<PlugInfo>())
					continue;
				var build = infos[i].TraitInfoOrDefault<BuildableInfo>();
				var duration = build == null || build.BuildDuration < 0 ? candidate.Cost : build.BuildDuration;
				var ticks = (long)duration * Math.Max(0, build?.BuildDurationModifier ?? 100) / 100;
				var priced = false;
				var userPresent = false;
				var combatRole = false;
				var armedOrSupport = false;
				var links = UpgradeRoles.Users(candidate.Name);
				long total = 0;
#if CAMEO_DEV_LOGGING
				long largest = 0;
				UpgradeParts parts = default;
#endif
				foreach (var link in links)
				{
					var unit = link.Unit;
					if (Info.UpgradeHasUsers && !unit.Beneficiary)
						continue;
					if (!UpgradeValueCA.Applies(link) || (!Info.UpgradeHasUsers && unit.Cost <= 0))
						continue;
					var held = Census().AliveInWorld(unit.Name);
					upgradeQueued.TryGetValue(unit.Name, out var number);
					if (Info.UpgradeHasUsers)
					{
						combatRole |= UpgradeValueCA.CombatRole(link);
						if (UpgradeValueCA.Present(unit, held, number))
						{
							userPresent = true;
							armedOrSupport |= unit.Role != UpgradeRole.Harvester && (unit.Armed || unit.Support);
						}

						if (unit.Cost <= 0)
							continue;
					}

					priced = true;
					var owned = (long)held * unit.Cost;
					var queued = (long)number * unit.Cost;
					var plan = UpgradePlan(link);
					if (owned + queued + plan <= 0)
						continue;

					var situation = link.Effect switch
					{
						UpgradeEffect.Armour when upgradeLosses => 1250,
						UpgradeEffect.Firepower or UpgradeEffect.Reload when upgradeFighting => 1250,
						UpgradeEffect.Range when upgradeAir => 1250,
						_ => 1000
					};
					var weight = UpgradeValueCA.Weight(UpgradeWeight((int)unit.Role), UpgradeWeight(7 + (int)link.Effect));
					var part = UpgradeValueCA.Benefit(link, owned, queued, plan, weight, situation);
					total += part;
#if CAMEO_DEV_LOGGING
					if (part > largest)
					{
						largest = part;
						parts = new UpgradeParts(link, owned, queued, plan, situation, weight, 0, 0);
					}
#endif
				}

				var score = UpgradeValueCA.Score(total, candidate.Cost, ticks, candidate.Weight);
				var value = Info.UpgradeHasUsers
					? UpgradeValueCA.WithUsers(score, links.Length > 0, candidate.TierUnlock,
						UpgradeValueCA.CanOpen(combatRole, userPresent, armedOrSupport))
					: priced ? score : (long?)null;
				if (!value.HasValue)
				{
#if CAMEO_DEV_LOGGING
					if (upgradeUnknown.Add(candidate.Name))
						UpgradeEvidence("untagged", candidate.Name, "reason=no_priced_user");
#endif
					continue;
				}

				candidates[i] = candidate with { RoleValue = value };
#if CAMEO_DEV_LOGGING
				upgradeParts[candidates[i]] = parts with { Total = total, Ticks = ticks };
#endif
			}
		}

#if CAMEO_DEV_LOGGING
		readonly record struct UpgradeParts(UpgradeRoleIndexCA.Link Link, long Owned, long Queued, long Plan,
			int Situation, int Weight, long Total, long Ticks)
		{
			public string Describe(UpgradeServiceCA.Candidate c)
			{
				var part = Total == 0 ? "none" : $"role={Link.Unit.Role} effect={Link.Effect} user={Link.Unit.Name} owned={Owned} queued={Queued} plan={Plan} percent={Link.Percent} situation={Situation} weight={Weight}";
				return $"{part} numerator={Total} cost={c.Cost} time={Ticks} yaml={c.Weight} score={c.RoleValue}";
			}
		}

		readonly Dictionary<UpgradeServiceCA.Candidate, UpgradeParts> upgradeParts = new();
		readonly HashSet<string> upgradeUnknown = new(StringComparer.Ordinal);
		(string, string, string) upgradeTop;
		int upgradeOfferDue;

		void UpgradeOffers()
		{
			var top = upgradeParts.Keys.OrderByDescending(c => c.RoleValue).ThenBy(c => c.Name, StringComparer.Ordinal).Take(3).ToArray();
			var names = (top.ElementAtOrDefault(0).Name, top.ElementAtOrDefault(1).Name, top.ElementAtOrDefault(2).Name);
			if (names == upgradeTop && world.WorldTick < upgradeOfferDue)
				return;

			upgradeTop = names;
			upgradeOfferDue = world.WorldTick + 250;
			foreach (var c in top)
				UpgradeEvidence("offer", c.Name, upgradeParts[c].Describe(c));
		}

		readonly Dictionary<string, string> upgradeIssued = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> upgradeFollow = new(StringComparer.Ordinal);

		void UpgradeEvidence(string kind, string name, string detail) =>
			Log.Write("debug", $"UPGRADE-VALUE t={world.WorldTick} seat={Array.IndexOf(world.Players, player)} kind={kind} item={name} {detail}");

		void UpgradeFollowUp()
		{
			foreach (var item in upgradeFollow.ToArray())
			{
				if (world.WorldTick < item.Value)
					continue;
				long value = 0;
				string last = null;
				foreach (var link in UpgradeRoles.Users(item.Key))
					if (link.Unit.Name != last && UpgradeValueCA.Applies(link) &&
						(!Info.UpgradeHasUsers || link.Unit.Beneficiary))
					{
						last = link.Unit.Name;
						value += (long)link.Unit.Cost * Census().AliveInWorld(last);
					}

				UpgradeEvidence("later", item.Key, $"helped_value={value} source={upgradeDone.Source(item.Key)}");
				upgradeFollow.Remove(item.Key);
			}
		}
#endif
	}
}
