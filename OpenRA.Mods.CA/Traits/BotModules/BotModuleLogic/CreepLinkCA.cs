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
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class CreepLinkCA
	{
		public enum Role { Plain, Ground, Air }

		static readonly BitSet<TargetableType> Air = new("Air");
		static readonly ConditionalWeakTable<ActorInfo, StartingWeapon> Weapons = new();

		// GrantConditionInfo is internal to Common. Read its public rules field once
		// per candidate type. Never infer the weapon from the actor name or tooltip.
		sealed class StartingWeapon
		{
			public readonly Role Kind;

			public StartingWeapon(ActorInfo info)
			{
				var symbols = new Dictionary<string, int>(StringComparer.Ordinal);
				foreach (var grant in info.TraitInfos<ConditionalTraitInfo>())
					if (grant.RequiresCondition == null && grant.GetType().FullName == "OpenRA.Mods.Common.Traits.GrantConditionInfo"
						&& grant.GetType().GetField("Condition")?.GetValue(grant) is string name)
						symbols[name] = 1;

				foreach (var arm in info.TraitInfos<ArmamentInfo>())
					if (arm.WeaponInfo != null && arm.RequiresCondition?.Evaluate(symbols) != false)
					{
						Kind = arm.WeaponInfo.IsValidTarget(Air) ? Role.Air : Role.Ground;
						break;
					}
			}
		}

		public static Role Weapon(ActorInfo a) => Weapons.GetValue(a, static info => new StartingWeapon(info)).Kind;

		sealed class Area
		{
			public readonly bool Creep;
			public readonly bool Extends;
			public readonly bool Colony;

			public Area(ActorInfo info)
			{
				var need = info.TraitInfoOrDefault<RequiresBuildableAreaInfo>();
				Creep = need?.AreaTypes.Contains("creep") == true;
				Extends = need != null && info.TraitInfos<GivesBuildableAreaInfo>().Any(g =>
					!g.OnlyAllowPlacementFromSelf && need.AreaTypes.Overlaps(g.AreaTypes)
					&& (!Creep || g.AreaTypes.Contains("creep")));
				Colony = Creep && Extends && info.HasTraitInfo<BuildableInfo>() && !info.HasTraitInfo<PlugInfo>() && !info.HasTraitInfo<RefineryInfo>();
			}
		}

		static readonly ConditionalWeakTable<ActorInfo, Area> Areas = new();
		static Area Facts(ActorInfo a) => Areas.GetValue(a, static info => new Area(info));
		public static bool NeedsCreep(ActorInfo a) => Facts(a).Creep;
		public static bool Extends(ActorInfo a, bool enabled) => enabled ? Facts(a).Extends : a.HasTraitInfo<GivesBuildableAreaInfo>();
		public static bool Colony(ActorInfo a) => Facts(a).Colony;
		public static bool Ordered(bool paidLink, bool claimedCover) => paidLink && !claimedCover;
		public static bool ColonyOnly(bool creep, bool other) => creep && !other;

		public static bool Preferred(Role role, bool air, bool ground) =>
			role == (air ? Role.Air : ground ? Role.Ground : Role.Plain);

		public static bool Admits(string wanted, string candidate, bool colony) =>
			colony && wanted != null && wanted == candidate;

		// ZERG-CRAWL-GOAL-01: with a standing goal nothing else is a goal. Without one, only the fields that lie nearer
		// to the front than the home does, in the planner's order; a rear field only when there is no such field.
		public static CPos[] ColonyGoals(CPos? standing, CPos[] next, CPos home, CPos front)
		{
			if (standing is CPos goal)
				return [goal];

			var reach = (front - home).LengthSquared;
			var forward = next.Where(f => (front - f).LengthSquared < reach).ToArray();
			return forward.Length > 0 ? forward : next;
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
		bool ColonyWant(IBotExpansionTargetProvider law, string name) =>
			baseBuilder.CreepCrawlOn && name != null && name == law?.WantedLinkBuilding
			&& world.Map.Rules.Actors.TryGetValue(name, out var a) && CreepLinkCA.Admits(law.WantedLinkBuilding, name, CreepLinkCA.Colony(a));

		bool ExtendsArea(ActorInfo a) => CreepLinkCA.Extends(a, baseBuilder.CreepCrawlOn);
	}
}
