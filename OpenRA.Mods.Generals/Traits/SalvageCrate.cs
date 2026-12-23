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

using System.Linq;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Marks a vehicle as a GLA salvager (retail KINDOF SALVAGER; Weapon is WEAPON_SALVAGER, Armor is ARMOR_SALVAGER).",
		"Only a salvager can pick up a salvage crate, and a salvager that kills an enemy vehicle makes it drop one (SalvageDropOnKilled).")]
	public class SalvagerInfo : TraitInfo
	{
		[Desc("Retail WEAPON_SALVAGER: a crate upgrades the weapon (condition WeaponCondition of the crate action), at most twice.")]
		public readonly bool Weapon = false;

		[Desc("Retail ARMOR_SALVAGER: a crate upgrades the armor (condition ArmorCondition of the crate action), at most twice.")]
		public readonly bool Armor = false;

		public override object Create(ActorInitializer init) { return new Salvager(this); }
	}

	public class Salvager
	{
		public readonly SalvagerInfo Info;

		public Salvager(SalvagerInfo info) { Info = info; }
	}

	[Desc("Retail CrateData SalvageCrateData (EA Crate.ini 119 to 125: KilledByType SALVAGER, KillerScience SCIENCE_GLA, CreationChance 1.0): when this vehicle is destroyed by a unit with the",
		"Salvager trait, it leaves a salvage crate where it died.")]
	public class SalvageDropOnKilledInfo : TraitInfo
	{
		[ActorReference]
		[FieldLoader.Require]
		[Desc("The crate actor.")]
		public readonly string Actor = null;

		[Desc("Internal name of the player that owns the crate.")]
		public readonly string InternalOwner = "Neutral";

		public override object Create(ActorInitializer init) { return new SalvageDropOnKilled(this); }
	}

	public class SalvageDropOnKilled : INotifyKilled
	{
		readonly SalvageDropOnKilledInfo info;

		public SalvageDropOnKilled(SalvageDropOnKilledInfo info) { this.info = info; }

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (e.Attacker == null || e.Attacker.IsDead || !e.Attacker.Info.HasTraitInfo<SalvagerInfo>() || e.Attacker.Owner == self.Owner)
				return;

			Log.Write("debug", "SalvageDrop: " + self.Info.Name + " killed by " + e.Attacker.Info.Name + ", crate dropped");
			var cell = self.Location;
			self.World.AddFrameEndTask(w =>
			{
				var owner = w.Players.FirstOrDefault(p => p.InternalName == info.InternalOwner) ?? w.WorldActor.Owner;
				w.CreateActor(info.Actor, new TypeDictionary { new OwnerInit(owner), new LocationInit(cell) });
			});
		}
	}

	[Desc("The retail outcome of a salvage crate (EA SalvageCrateCollide.cpp 75 to 115, Crate.ini 197 to 207), in this order: an armor upgrade if the collector is an armor salvager below level two;",
		"else a weapon upgrade if it is a weapon salvager below level two (WeaponChance 100 percent); else a veterancy level with LevelChance percent; else MinMoney to MaxMoney cash.",
		"Only a unit with the Salvager trait can collect it.")]
	public class SalvageCrateActionInfo : CrateActionInfo
	{
		[Desc("External condition of the weapon upgrade (the pack's scrap_create_bonus, TotalCap 2).")]
		public readonly string WeaponCondition = "scrap_create_bonus";

		[Desc("External condition of the armor upgrade (TotalCap 2).")]
		public readonly string ArmorCondition = "scrap_armor_bonus";

		[Desc("Retail LevelChance: percent chance of a veterancy level when no upgrade applies (the rest is money).")]
		public readonly int LevelChance = 25;

		[Desc("Retail MinMoney.")]
		public readonly int MinMoney = 25;

		[Desc("Retail MaxMoney.")]
		public readonly int MaxMoney = 75;

		public override object Create(ActorInitializer init) { return new SalvageCrateAction(init.Self, this); }
	}

	public enum SalvageOutcome { Armor, Weapon, Level, Money }

	public class SalvageCrateAction : CrateAction
	{
		readonly Actor self;
		readonly SalvageCrateActionInfo info;

		public SalvageCrateAction(Actor self, SalvageCrateActionInfo info)
			: base(self, info)
		{
			this.self = self;
			this.info = info;
		}

		/// <summary>The retail order. levelRoll is a number 0 to 99.</summary>
		public static SalvageOutcome Decide(bool canArmor, bool canWeapon, bool canLevel, int levelRoll, int levelChance)
		{
			if (canArmor)
				return SalvageOutcome.Armor;

			if (canWeapon)
				return SalvageOutcome.Weapon;

			if (canLevel && levelRoll < levelChance)
				return SalvageOutcome.Level;

			return SalvageOutcome.Money;
		}

		static ExternalCondition Free(Actor a, string condition, Actor source) =>
			a.TraitsImplementing<ExternalCondition>().FirstOrDefault(t => t.Info.Condition == condition && t.CanGrantCondition(source));

		public override int GetSelectionShares(Actor collector)
		{
			return collector.Info.HasTraitInfo<SalvagerInfo>() ? info.SelectionShares : 0;
		}

		public override void Activate(Actor collector)
		{
			var kind = collector.Info.TraitInfo<SalvagerInfo>();
			var armor = kind.Armor ? Free(collector, info.ArmorCondition, self) : null;
			var weapon = kind.Weapon ? Free(collector, info.WeaponCondition, self) : null;
			var ge = collector.TraitOrDefault<GainsExperience>();
			var roll = self.World.SharedRandom.Next(100);
			var outcome = Decide(armor != null, weapon != null, ge != null && ge.CanGainLevel, roll, info.LevelChance);

			switch (outcome)
			{
				case SalvageOutcome.Armor:
					armor.GrantCondition(collector, self, 0);
					break;
				case SalvageOutcome.Weapon:
					weapon.GrantCondition(collector, self, 0);
					break;
				case SalvageOutcome.Level:
					ge.GiveLevels(1);
					break;
				default:
					var amount = info.MinMoney >= info.MaxMoney ? info.MinMoney : self.World.SharedRandom.Next(info.MinMoney, info.MaxMoney + 1);
					collector.World.AddFrameEndTask(w =>
					{
						var cash = collector.Owner.PlayerActor.Trait<PlayerResources>().ChangeCash(amount);
						w.Add(new FloatingText(collector.CenterPosition, collector.OwnerColor(), FloatingText.FormatCashTick(cash), 30));
					});
					break;
			}

			Log.Write("debug", "SalvageCrate: " + collector.Info.Name + " collected, outcome " + outcome);

			base.Activate(collector);
		}
	}
}
