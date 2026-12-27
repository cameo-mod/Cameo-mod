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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public enum UpgradeRole { Infantry, Vehicle, Air, Naval, Defence, Harvester, Building }
	public enum UpgradeEffect { Firepower, Armour, Range, Speed, Reload, Cost, Time, Ability, Unlock }

	public class BotUpgradeRoleInfo : TraitInfo<BotUpgradeRole>
	{
		public readonly UpgradeRole[] Roles = [];
		public readonly UpgradeEffect Effect = UpgradeEffect.Ability;
		public readonly int Percent = 100;
	}

	public class BotUpgradeRole { }

	public sealed class UpgradeRoleIndexCA
	{
		public readonly record struct User(string Name, UpgradeRole Role, int Cost, bool Armed, string[] Queues, bool Support = false, bool EmptyTransport = false)
		{
			public bool Beneficiary => !EmptyTransport && (Armed || Support || Role is UpgradeRole.Harvester or UpgradeRole.Building);
		}
		public readonly record struct Link(User Unit, UpgradeEffect Effect, int Percent);

		static readonly BitSet<TargetableType> Infantry = new("Infantry");
		static readonly BitSet<TargetableType> Naval = new("Ship");
		static readonly ConditionalWeakTable<World, Dictionary<string, UpgradeRoleIndexCA>> Cache = new();
		readonly Dictionary<string, Link[]> links = new(StringComparer.Ordinal);
		readonly Dictionary<string, string[]> produces = new(StringComparer.Ordinal);

		public Link[] Users(string name) => links.TryGetValue(name, out var found) ? found : Array.Empty<Link>();
		public string[] Produces(string name) => produces.TryGetValue(name, out var found) ? found : Array.Empty<string>();

		public static UpgradeRoleIndexCA For(World world, string[] queues)
		{
			var profiles = Cache.GetOrCreateValue(world);
			var key = string.Join("\n", queues);
			if (!profiles.TryGetValue(key, out var index))
				profiles.Add(key, index = new UpgradeRoleIndexCA(world.Map.Rules, queues));

			return index;
		}

		static UpgradeRole Role(ActorInfo actor, bool armed)
		{
			if (actor.HasTraitInfo<HarvesterInfo>())
				return UpgradeRole.Harvester;
			if (actor.HasTraitInfo<BuildingInfo>())
				return armed ? UpgradeRole.Defence : UpgradeRole.Building;
			if (actor.HasTraitInfo<AircraftInfo>())
				return UpgradeRole.Air;
			if (actor.GetAllTargetTypes().Overlaps(Naval))
				return UpgradeRole.Naval;

			return actor.GetAllTargetTypes().Overlaps(Infantry) ? UpgradeRole.Infantry : UpgradeRole.Vehicle;
		}

		// Probe a positive edge, including a lower tier that switches off at the next tier.
		public static bool Enables(BooleanExpression condition, string name)
		{
			if (condition == null || string.IsNullOrEmpty(name) || !condition.Variables.Contains(name))
				return false;

			var values = new Dictionary<string, int>(StringComparer.Ordinal);
			for (var bit = 0; bit <= 1; bit++)
			{
				foreach (var variable in condition.Variables)
					values[variable] = bit;
				values[name] = 0;
				var before = condition.Evaluate(values);
				values[name] = 1;
				if (!before && condition.Evaluate(values))
					return true;
			}

			return false;
		}

		public static bool Visual(string type) =>
			type.StartsWith("With", StringComparison.Ordinal) || type.StartsWith("Render", StringComparison.Ordinal) ||
			type is "ActorStatValuesInfo" or "BodyOrientationInfo" or "SelectionDecorationsInfo";

		static (UpgradeEffect Effect, int Percent) EffectOf(ConditionalTraitInfo trait) => trait switch
		{
			ArmamentInfo _ => (UpgradeEffect.Firepower, 100),
			FirepowerMultiplierInfo fire => (UpgradeEffect.Firepower, fire.Modifier - 100),
			DamageMultiplierInfo damage => (UpgradeEffect.Armour, 100 - damage.Modifier),
			RangeMultiplierInfo range => (UpgradeEffect.Range, range.Modifier - 100),
			SpeedMultiplierInfo speed => (UpgradeEffect.Speed, speed.Modifier - 100),
			ReloadDelayMultiplierInfo reload => (UpgradeEffect.Reload, 100 - reload.Modifier),
			_ => (UpgradeEffect.Ability, 100)
		};

		UpgradeRoleIndexCA(Ruleset rules, string[] queues)
		{
			var actors = rules.Actors.Values.OrderBy(a => a.Name, StringComparer.Ordinal).ToArray();
			var upgrades = actors.Where(a => !a.HasTraitInfo<PlugInfo>() && a.TraitInfos<BuildableInfo>().Any(b => b.Queue.Any(q => queues.Contains(q)))).ToArray();
			var byToken = new Dictionary<string, List<string>>(StringComparer.Ordinal);
			var targets = upgrades.ToDictionary(a => a.Name, _ => new Dictionary<(string Name, UpgradeEffect Effect), Link>(), StringComparer.Ordinal);
			foreach (var upgrade in upgrades)
			{
				var provided = upgrade.TraitInfos<ITechTreePrerequisiteInfo>().SelectMany(p => p.Prerequisites(upgrade));
				foreach (var token in provided.Append(upgrade.Name).Distinct(StringComparer.Ordinal))
				{
					if (!byToken.TryGetValue(token, out var list))
						byToken.Add(token, list = new List<string>());
					list.Add(upgrade.Name);
				}
			}

			var users = new List<User>();
			foreach (var actor in actors)
			{
				// The first shellmap player builds this index for all unit types. Yield UI time
				// between actors without changing the index, actor order or simulation.
				if (Game.MenuLoading)
					Game.PumpStartupMenu();

				var production = actor.TraitInfos<ProductionInfo>().SelectMany(p => p.Produces).Distinct().ToArray();
				if (production.Length > 0)
					produces[actor.Name] = production;
				if (targets.ContainsKey(actor.Name) || actor.HasTraitInfo<PlugInfo>())
					continue;

				var arms = actor.TraitInfos<ArmamentInfo>().Where(a => a.WeaponInfo != null).ToList();
				var armed = arms.Count != 0;
				var healOnly = armed && arms.All(a => !string.IsNullOrEmpty(a.Weapon)) && AirDropAdmissionCA.Heals(rules, arms) &&
					!arms.Any(a => a.WeaponInfo.Warheads.Any(w => w is DamageWarhead damage && damage.Damage > 0));
				var unit = new User(actor.Name, Role(actor, armed), actor.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0,
					armed, actor.TraitInfos<BuildableInfo>().SelectMany(b => b.Queue).Distinct().ToArray(),
					healOnly || actor.HasTraitInfo<InstantlyRepairsInfo>() || actor.HasTraitInfo<RepairsUnitsInfo>(),
					(!armed || healOnly) && actor.HasTraitInfo<CargoInfo>() &&
					(actor.HasTraitInfo<AircraftInfo>() || actor.HasTraitInfo<MobileInfo>()) &&
					!actor.TraitInfos<CargoInfo>().Any(c => c.InitialUnits.Length != 0));
				if (unit.Cost > 0 && unit.Queues.Length > 0)
					users.Add(unit);

				void Add(IEnumerable<string> tokens, UpgradeEffect effect, int percent)
				{
					if (percent <= 0)
						return;
					foreach (var raw in tokens)
					{
						var token = UpgradeArmyFloorExitCA.RequiredToken(raw);
						if (string.IsNullOrEmpty(token) || token[0] == '!' || !byToken.TryGetValue(token, out var names))
							continue;
						foreach (var name in names)
						{
							var map = targets[name];
							var key = (actor.Name, effect);
							if (!map.TryGetValue(key, out var old) || old.Percent < percent)
								map[key] = new Link(unit, effect, percent);
						}
					}
				}

				foreach (var b in actor.TraitInfos<BuildableInfo>())
					Add(b.Prerequisites, UpgradeEffect.Unlock, 100);
				foreach (var power in actor.TraitInfos<SupportPowerInfo>())
					Add(power.Prerequisites.Values.SelectMany(v => v), UpgradeEffect.Unlock, 100);
				foreach (var cost in actor.TraitInfos<ProductionCostMultiplierInfo>())
					if (cost.Queue.Count == 0 || cost.Queue.Overlaps(unit.Queues))
						Add(cost.Prerequisites, UpgradeEffect.Cost, 100 - cost.Multiplier);
				foreach (var time in actor.TraitInfos<ProductionTimeMultiplierInfo>())
					if (time.Queue.Count == 0 || time.Queue.Overlaps(unit.Queues))
						Add(time.Prerequisites, UpgradeEffect.Time, 100 - time.Multiplier);
				foreach (var grant in actor.TraitInfos<GrantConditionOnPrerequisiteInfo>())
					foreach (var trait in actor.TraitInfos<ConditionalTraitInfo>())
						if (!Visual(trait.GetType().Name) && Enables(trait.RequiresCondition, grant.Condition))
						{
							var effect = EffectOf(trait);
							Add(grant.Prerequisites, effect.Effect, effect.Percent);
						}
			}

			foreach (var upgrade in upgrades)
			{
				var map = targets[upgrade.Name];
				if (map.Count == 0)
					foreach (var tag in upgrade.TraitInfos<BotUpgradeRoleInfo>())
						foreach (var unit in users)
							if (tag.Roles.Contains(unit.Role) && tag.Percent > 0)
								map[(unit.Name, tag.Effect)] = new Link(unit, tag.Effect, tag.Percent);

				links.Add(upgrade.Name, map.Values.OrderBy(x => x.Unit.Name, StringComparer.Ordinal).ThenBy(x => x.Effect).ToArray());
			}

#if CAMEO_DEV_LOGGING
			var missing = upgrades.Where(a => Users(a.Name).Length == 0).Select(a => a.Name).ToArray();
			Log.Write("debug", $"UPGRADE-ROLE-INDEX total={upgrades.Length} untagged={missing.Length} names={string.Join(",", missing)}");
#endif
		}
	}
}
