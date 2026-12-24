#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenRA.GameRules;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	[Desc("Matches a preferred bunker passenger with its reserved seat. Use the same nonempty tag on both actors.")]
	public sealed class BotBunkerSeatInfo : TraitInfo
	{
		[FieldLoader.Require]
		public readonly string Tag = null;

		public override object Create(ActorInitializer init) => new object();
	}

	public static class BotBunkerRule
	{
		static readonly ConditionalWeakTable<Ruleset, Dictionary<ActorInfo, int>> Catalogs = new();

		static Dictionary<ActorInfo, int> BuildCatalog(Ruleset rules)
		{
			var infantry = rules.Actors.Values.Where(actor => actor.HasTraitInfo<BuildableInfo>()
				&& actor.HasTraitInfo<WithInfantryBodyInfo>() && actor.HasTraitInfo<MobileInfo>()).ToArray();
			var result = new Dictionary<ActorInfo, int>();
			foreach (var actor in rules.Actors.Values.Where(IsCandidate))
			{
				var crew = infantry.Where(unit => Weight(actor, unit) > 0).ToArray();
				if (crew.Length == 0)
					continue;

				var arms = actor.TraitInfo<AttackGarrisonedInfo>().Armaments;
				var weapons = crew.SelectMany(unit => unit.TraitInfos<ArmamentInfo>().Where(arm => arms.Contains(arm.Name)))
					.Concat(actor.TraitInfos<ArmamentInfo>());
				var range = weapons.Select(arm => arm.Weapon != null && rules.Weapons.TryGetValue(arm.Weapon.ToLowerInvariant(), out var weapon)
					? weapon.Range.Length : 0).DefaultIfEmpty(0).Max();
				result.Add(actor, range);
			}

			return result;
		}

		static bool IsCandidate(ActorInfo actor) =>
			actor.HasTraitInfo<BuildingInfo>() && !actor.HasTraitInfo<MobileInfo>()
			&& actor.TraitInfoOrDefault<AttackGarrisonedInfo>() is { Armaments.Length: > 0 }
			&& (actor.HasTraitInfo<CargoInfo>() || actor.HasTraitInfo<GarrisonableInfo>());

		public static void Prepare(Ruleset rules) => Catalogs.GetValue(rules, BuildCatalog);

		public static bool CrewSite(Ruleset rules, ActorInfo actor) => Catalogs.GetValue(rules, BuildCatalog).ContainsKey(actor);

		public static int CrewSiteRange(Ruleset rules, ActorInfo actor) => Catalogs.GetValue(rules, BuildCatalog).GetValueOrDefault(actor);

		public static bool IsBunker(Ruleset rules, ActorInfo actor) =>
			!actor.HasTraitInfo<ArmamentInfo>() && CrewSite(rules, actor);

		public static bool PlannerFragile(Ruleset rules, ActorInfo actor, bool enabled) =>
			BotFragileRule.IsFragile(actor) && !(enabled && CrewSite(rules, actor));

		public static string SeatTag(ActorInfo actor) => actor.TraitInfoOrDefault<BotBunkerSeatInfo>()?.Tag;

		public static bool Managed(Actor bunker) => Managed(bunker.Owner, bunker.Info);

		public static bool Managed(Player player, ActorInfo bunker) =>
			CrewSite(player.World.Map.Rules, bunker)
			&& player.PlayerActor.TraitsImplementing<IBotBunkerCrewProvider>().Any(p => p.OwnsBunkers);

		public static bool ReservedHero(Actor infantry) => SeatTag(infantry.Info) != null
			&& infantry.Owner.PlayerActor.TraitsImplementing<IBotBunkerCrewProvider>().Any(p => p.ReservesHero(infantry));

		public static bool Preferred(ActorInfo bunker, ActorInfo infantry) =>
			SeatTag(bunker) is { Length: > 0 } tag && string.Equals(tag, SeatTag(infantry), StringComparison.Ordinal);

		public static int OrdinaryCapacity(int capacity, int reserve) => Math.Max(0, capacity - reserve);

		public static bool OrdinaryCrew(ActorInfo bunker, ActorInfo infantry) =>
			SeatTag(infantry) == null && !infantry.TraitInfos<BuildableInfo>().Any(b => b.BuildLimit > 0)
			&& Weight(bunker, infantry) > 0;

		public static bool AllowsStart(bool outstanding, bool undermanned, bool crewAvailable) =>
			!outstanding && !undermanned && crewAvailable;

		public static bool Undermanned(int desired, int occupied, bool aCrewMemberFits) =>
			occupied < desired && (occupied == 0 || aCrewMemberFits);

		public const int RouteGateTicks = 1500;

		public static bool RouteStillBlocksStarts(int now, int firstFailedRoute) =>
			firstFailedRoute < 0 || (long)now - firstFailedRoute < RouteGateTicks;

		public enum HeroOrder { Stay, Bunker, Home, Free }

		public static HeroOrder HeroAssignment(bool attacking, bool atHome, bool beyondFieldDistance, int noRouteTicks)
		{
			if (attacking)
				return HeroOrder.Stay;
			if (noRouteTicks >= 1500)
				return HeroOrder.Free;

			return !atHome && beyondFieldDistance ? HeroOrder.Home : HeroOrder.Bunker;
		}

		public static int ApproachCost(int threat, long distanceToBunkerSquared) => distanceToBunkerSquared <= 36
			? Math.Clamp(threat, 0, 5000) : threat >= FragileRearCA.FightMinValue ? int.MaxValue : 0;

		public static int Weight(ActorInfo bunker, ActorInfo infantry)
		{
			if (!infantry.HasTraitInfo<WithInfantryBodyInfo>() || !infantry.HasTraitInfo<MobileInfo>()
				|| bunker.TraitInfoOrDefault<AttackGarrisonedInfo>() is not { } attack
				|| !infantry.TraitInfos<ArmamentInfo>().Any(arm => attack.Armaments.Contains(arm.Name)))
				return 0;

			if (bunker.TraitInfoOrDefault<CargoInfo>() is { } cargo)
				return infantry.TraitInfoOrDefault<PassengerInfo>() is { } passenger && cargo.Types.Contains(passenger.CargoType)
					? Math.Max(1, passenger.Weight) : 0;

			return bunker.TraitInfoOrDefault<GarrisonableInfo>() is { } garrison
				&& infantry.TraitInfoOrDefault<GarrisonerInfo>() is { } garrisoner && garrison.Types.Contains(garrisoner.GarrisonType)
				? garrisoner.Weight : 0;
		}

		public static int Capacity(ActorInfo bunker) => bunker.TraitInfoOrDefault<CargoInfo>()?.MaxWeight
			?? bunker.TraitInfoOrDefault<GarrisonableInfo>()?.MaxWeight ?? 0;
	}

	public interface IBotBunkerCrewProvider
	{
		bool OwnsBunkers { get; }
		bool AllowsBunkerStart(ActorInfo bunker);
		void NoteBunkerStart(ActorInfo bunker);
		bool ReservesHero(Actor unit);
	}

	public static partial class AblationIds
	{
		public const string BunkerManned01 = "bunker_manned_01";
	}
}
