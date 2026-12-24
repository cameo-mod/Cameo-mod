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
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static class AirDropAdmissionCA
	{
		public static bool Eligible(bool aircraft, bool passengers, bool attack, int weapons, bool heals, bool damaging) =>
			aircraft && passengers && !damaging && (weapons == 0 ? !attack : heals);

		public static long GroundCharge(bool mission, bool waiting, long price) => mission && !waiting ? price : 0;

		public static bool Fits(long army, long raiding, int price, int capPercent, bool approved, bool occupied) =>
			approved && !occupied && price > 0 && raiding >= 0 &&
			price <= ArmyPlanCA.HarassCap(Math.Max(0, army), Math.Clamp(capPercent, 0, 25)) - raiding;

		// Shared with the support list. A mixed warhead may qualify there but never for a drop.
		internal static bool Heals(Ruleset rules, List<ArmamentInfo> arms) =>
			arms.Count > 0 && arms.All(a =>
				rules.Weapons.TryGetValue(a.Weapon.ToLowerInvariant(), out var weapon) &&
				weapon.Warheads.Any(w => w is DamageWarhead dw && dw.Damage < 0 &&
					dw.ValidRelationships.HasRelationship(PlayerRelationship.Ally)));

		internal static bool Matches(Ruleset rules, ActorInfo actor)
		{
			if (!actor.HasTraitInfo<AircraftInfo>() || !actor.TraitInfos<CargoInfo>().Any(c => c.InitialUnits.Length > 0))
				return false;

			return Unarmed(rules, actor);
		}

		internal static bool Unarmed(Ruleset rules, ActorInfo actor)
		{
			var arms = actor.TraitInfos<ArmamentInfo>().Where(a => !string.IsNullOrEmpty(a.Weapon)).ToList();
			var damage = arms.Any(a => !rules.Weapons.TryGetValue(a.Weapon.ToLowerInvariant(), out var weapon)
				|| weapon.Warheads.Any(w => w is DamageWarhead dw && dw.Damage > 0));
			return Eligible(true, true, actor.HasTraitInfo<AttackBaseInfo>(), arms.Count, Heals(rules, arms), damage);
		}
	}

	public partial class UnitBuilderBotModuleCA
	{
		internal readonly Dictionary<string, int> DropTypes = new(StringComparer.Ordinal);
		internal bool AirDropOn => Info.AirDropRaid && switchesActive && !IsTraitDisabled;

		void IndexAirDrops()
		{
			if (!Info.AirDropRaid)
				return;
			foreach (var info in world.Map.Rules.Actors.Values)
				if (AirDropAdmissionCA.Matches(world.Map.Rules, info))
					DropTypes.Add(info.Name, Math.Max(0, info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0));
		}

		SquadManagerBotModuleCA DropOwner() =>
			player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstOrDefault(m => !m.IsTraitDisabled);

		bool DropRefused(string name) =>
			AirDropOn && DropTypes.TryGetValue(name, out var cost) && DropOwner()?.CanBuyDrop(name, cost) != true;

		void NoteDropStart(string name)
		{
			if (AirDropOn && DropTypes.TryGetValue(name, out var cost))
				DropOwner()?.ReserveDrop(name, cost);
		}
	}

	public partial class SquadManagerBotModuleCA
	{
		UnitBuilderBotModuleCA[] dropBuyers;
		IBotOwnAssets dropAssets;
		UnitBuilderBotModuleCA dropBuyer;
		string dropOrder;
		int dropOrderTick;
		int dropPrice;
		bool dropWaiting;
		bool carrierLoaded;
		Actor dropLoaded;
		readonly HashSet<Actor> dropParty = [];
		Actor dropCarrier = null;
		int dropVisit = int.MinValue;
		int dropVersion = -1;

		internal sealed record DropPermit(string Type, int Expires, uint Target, CPos Objective, CPos Landing, CPos Home, IReadOnlyList<CPos> Path);
		internal DropPermit AirPermit { get; set; }
		internal DropPermit BoughtPermit { get; private set; }

		void DropProviders(Actor self)
		{
			dropBuyers = self.TraitsImplementing<UnitBuilderBotModuleCA>().ToArray();
			dropAssets = self.TraitOrDefault<IBotOwnAssets>();
		}

		// One answer per buyer visit. Only the issue path consumes a permit.
		internal bool CanBuyDrop(string name, int cost)
		{
			if (AirPermit is not { } p || p.Type != name || p.Expires < World.WorldTick || p.Path.Count == 0 ||
				dropAssets?.Armed != true || dropBuyer == null || !dropBuyer.AirDropOn)
				return false;

			if (!RefreshDrop(World.WorldTick) || !CurrentDrop(p, p.Path[0]))
				return false;

			var army = WholeRaidArmy(null, out var active);
			return AirDropAdmissionCA.Fits(army, active, cost, Info.HarassCapPercent, true,
				dropPrice > 0 || dropOrder != null || dropLoaded != null || dropCarrier != null || dropParty.Count != 0);
		}

		internal void ReserveDrop(string name, int price)
		{
			dropOrder = name;
			dropOrderTick = World.WorldTick;
			dropPrice = price;
			BoughtPermit = AirPermit;
			AirPermit = null;
		}

		long DropCommitted
		{
			get
			{
				if (dropBuyer == null || !dropBuyer.AirDropOn)
					return 0;

				var flying = dropCarrier != null && carrierLoaded && dropBuyer.DropTypes.ContainsKey(dropCarrier.Info.Name);
				long value = AirDropAdmissionCA.GroundCharge(flying, dropWaiting, flying ? dropBuyer.DropTypes[dropCarrier.Info.Name] : 0);
				if (carrierLoaded)
					return value;
				foreach (var unit in dropParty)
					if (unit.IsInWorld && !unit.IsDead && unit.Owner == Player)
						value += UnitValue(unit);
				return value;
			}
		}

		public bool DropEnabled => dropBuyer?.AirDropOn == true;

		public bool DropReserved(Actor actor) =>
			dropBuyer != null && dropBuyer.AirDropOn && (dropParty.Contains(actor) || actor == dropCarrier ||
				(dropBuyer.DropTypes.ContainsKey(actor.Info.Name) && actor.TraitsImplementing<Cargo>().Any(c => !c.IsEmpty())));

		void DropVisit(IBot bot)
		{
			if (dropBuyer == null || !dropBuyer.AirDropOn)
			{
				dropBuyer = null;
				foreach (var builder in dropBuyers)
					if (builder.AirDropOn)
					{
						dropBuyer = builder;
						break;
					}

				if (dropBuyer == null)
					return;
			}

			if (dropAssets?.Armed != true)
				return;

			var now = World.WorldTick;
			var version = dropAssets.VersionOf(OwnAssetClass.Aircraft);
			if ((landingWake && now != dropVisit) || dropVisit == int.MinValue || now - dropVisit >= 25 || version != dropVersion || (dropCarrier != null && now - dropVisit >= 5))
			{
				landingWake = landingPending = false;
#if CAMEO_DEV_LOGGING
				using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("drop_refresh");
#endif
				dropVisit = now;
				dropVersion = version;
				dropLoaded = null;
				carrierLoaded = false;
				foreach (var unit in dropAssets.Of(OwnAssetClass.Aircraft))
				{
					if (!unit.IsInWorld || unit.IsDead || unit.Owner != Player || !dropBuyer.DropTypes.ContainsKey(unit.Info.Name)
						|| !unit.TraitsImplementing<Cargo>().Any(c => !c.IsEmpty()))
						continue;

					carrierLoaded |= unit == dropCarrier;
					dropLoaded ??= unit;
					if (unit.Info.Name == dropOrder)
					{
						dropOrder = null;
						dropPrice = 0;
					}
				}

				if (dropOrder != null && now - dropOrderTick >= 300 &&
					Census != null && CensusInFlight(dropOrder) == 0)
				{
					dropOrder = null;
					dropPrice = 0;
					BoughtPermit = null;
				}

				DropMission(bot, now);
			}
		}

		partial void DropMission(IBot bot, int now);
	}
}
