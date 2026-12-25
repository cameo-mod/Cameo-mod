#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;
using SpreadDamageWarhead = OpenRA.Mods.Cameo.Warheads.SpreadDamageWarhead;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Generals immunities that must survive the tables: Versus rows of 0, through the real warheads with the real table rows.
	/// Weapon, unit and table values are those of the resolved rules at 802 (27f1c98ab).</summary>
	[TestFixture]
	public sealed class GeneralsImmunityTest
	{
		const string Rows =
			"U\tgla_jarmenkell\tLight\tInfantry\tHero\t20\tHero\t1000000\n" +
			"U\tusa_humvee\tLight\tVehicle\tLight combat vehicle\t20\tLight combat vehicle\t1200000\n" +
			"W\tgla_kellsniper\tHero\t900000\tSmall arms\tBullet\tHero\n" +
			"T\t0\tSmall arms\tLight\t196\n" +
			"T\t1\tBullet\tVehicle\t113\n" +
			"T\t2\tHero\tLight combat vehicle\t100\n" +
			"U\tchina_overlordtank\tHeavy\tVehicle\tTank\t40\tTank\t1028000\n" +
			"T\t0\tSmall arms\tHeavy\t47\n" +
			"T\t2\tHero\tTank\t86\n" +
			"U\tgla_battlebus\tHeavy\tVehicle\tLight combat vehicle\t40\tLight combat vehicle\t1000000\n" +
			"U\tchina_dragontank\tMedium\tVehicle\tTank\t30\tTank\t915000\n" +
			"U\tchina_leangdragontank\tMedium\tVehicle\tTank\t30\tTank\t915000\n" +
			"W\tchina_dragonflamer\tTank\t586000\tFire\tSpray\tTank\n" +
			"T\t0\tFire\tMedium\t77\n" +
			"T\t1\tSpray\tVehicle\t105\n" +
			"T\t2\tTank\tTank\t97\n" +
			"W\tchina_dragonfirestorm\tTank\t600000\tExplosive\tCannon\tTank\n" +
			"T\t0\tExplosive\tMedium\t52\n" +
			"T\t1\tCannon\tVehicle\t186\n" +
			"U\tusa_avenger\tHeavy\tVehicle\tAnti-air\t40\tAnti-air\t1000000\n" +
			"U\tusa_raptor\tLight\tAircraft\tFighter\t20\tFighter\t983000\n" +
			"W\tusa_avengerpdlaser\tAnti-air\t812000\tLaser\tBeam\tAnti-air\n" +
			"T\t0\tLaser\tLight\t63\n" +
			"T\t1\tBeam\tAircraft\t79\n" +
			"T\t2\tAnti-air\tFighter\t122\n";

		sealed record Head(string Name, int Damage, string ValidTargets, string Versus);

		sealed record Case(string Shooter, string Weapon, string WeaponValidTargets, string Victim, int Health, string Types, string[] Armors,
			int WarheadsThatReach, Head[] Heads);

		static readonly Case[] Cases =
		[
			new("gla_jarmenkell", "gla_kellsniper", "Infantry, LoadedVehicle, SniperPassThrough", "usa_humvee", 35000,
				"Chronobeamable, DriverKill, Ground, IronCurtainable, LoadedVehicle, Magnefreezable, MindControl, SquidGrab, TerrorDronable, Vehicle, VehicleDisguise, blindable, bloodlust_target, corrodible, haste_target, ivanattachable, lockable, snareable", ["Light", "GenHumveeArmor_Light"], 1,
				[new("1Dam", 21600, "Infantry", "Flak=200;None=200;Wood=0;GenAirplaneArmor_Light=0;GenAntiAirVehicle_Light=0;GenAntiAirVehicle_Medium=0;GenAvengerArmor_Heavy=0;GenBaseDefenseArmor_Heavy=0;GenBattleBusTruckArmor_Heavy=0;GenChinookArmor_Heavy=0;GenChinookArmor_Light=0;GenComancheArmor_Light=0;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=100;GenInvulnerableArmor_Heavy=1;GenStingerSiteArmor_Heavy=100;GenStructureArmorInternetCenter_Heavy=0;GenStructureArmorTough_Concrete=0;GenStructureArmor_Concrete=0;GenStructureArmor_Heavy=0;GenTankArmor_Heavy=0;GenTankArmor_Light=0;GenTankArmor_Medium=0;GenToxinTruckArmor_Light=0;GenTruckArmor_Heavy=0;GenTruckArmor_Light=0;GenTruckArmor_Medium=0;GenHazMatHumanArmor_Flak=100;GenHazMatHumanArmor_None=100;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=0;GenInfGen_HumanArmor_None=100;GenQuadCannonArmor_Medium=0"),
				 new("2Clear", 12500, "LoadedVehicle", "GenAirplaneArmor_Light=0;GenAntiAirVehicle_Medium=0;GenAvengerArmor_Heavy=0;GenBaseDefenseArmor_Heavy=0;GenBattleBusTruckArmor_Heavy=0;GenChinookArmor_Heavy=0;GenChinookArmor_Light=0;GenComancheArmor_Light=0;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=100;GenHazMatHumanArmor_Flak=200;GenHazMatHumanArmor_None=200;GenHumanArmor_Flak=200;GenHumanArmor_None=200;GenHumveeArmor_Light=0;GenInfGen_HumanArmor_None=200;GenInvulnerableArmor_Heavy=1;GenQuadCannonArmor_Medium=0;GenStingerSiteArmor_Heavy=100;GenStructureArmorInternetCenter_Heavy=0;GenStructureArmorTough_Concrete=0;GenStructureArmorTough_Wood=0;GenStructureArmor_Concrete=0;GenStructureArmor_Heavy=0;GenStructureArmor_Wood=0;GenTankArmor_Heavy=0;GenTankArmor_Light=0;GenTankArmor_Medium=0;GenToxinTruckArmor_Light=0;GenTruckArmor_Heavy=0;GenTruckArmor_Light=0;GenTruckArmor_Medium=0")]),
			new("gla_jarmenkell", "gla_kellsniper", "Infantry, LoadedVehicle, SniperPassThrough", "china_overlordtank", 136000,
				"Chronobeamable, DriverKill, Ground, IronCurtainable, LoadedVehicle, Magnefreezable, MindControl, SquidGrab, Tank, TerrorDronable, Vehicle, VehicleDisguise, blindable, bloodlust_target, corrodible, haste_target, ivanattachable, lockable, snareable", ["Heavy", "GenTankArmor_Heavy"], 1,
				[new("1Dam", 21600, "Infantry", "Flak=200;None=200;Wood=0;GenAirplaneArmor_Light=0;GenAntiAirVehicle_Light=0;GenAntiAirVehicle_Medium=0;GenAvengerArmor_Heavy=0;GenBaseDefenseArmor_Heavy=0;GenBattleBusTruckArmor_Heavy=0;GenChinookArmor_Heavy=0;GenChinookArmor_Light=0;GenComancheArmor_Light=0;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=100;GenInvulnerableArmor_Heavy=1;GenStingerSiteArmor_Heavy=100;GenStructureArmorInternetCenter_Heavy=0;GenStructureArmorTough_Concrete=0;GenStructureArmor_Concrete=0;GenStructureArmor_Heavy=0;GenTankArmor_Heavy=0;GenTankArmor_Light=0;GenTankArmor_Medium=0;GenToxinTruckArmor_Light=0;GenTruckArmor_Heavy=0;GenTruckArmor_Light=0;GenTruckArmor_Medium=0;GenHazMatHumanArmor_Flak=100;GenHazMatHumanArmor_None=100;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=0;GenInfGen_HumanArmor_None=100;GenQuadCannonArmor_Medium=0"),
				 new("2Clear", 12500, "LoadedVehicle", "GenAirplaneArmor_Light=0;GenAntiAirVehicle_Medium=0;GenAvengerArmor_Heavy=0;GenBaseDefenseArmor_Heavy=0;GenBattleBusTruckArmor_Heavy=0;GenChinookArmor_Heavy=0;GenChinookArmor_Light=0;GenComancheArmor_Light=0;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=100;GenHazMatHumanArmor_Flak=200;GenHazMatHumanArmor_None=200;GenHumanArmor_Flak=200;GenHumanArmor_None=200;GenHumveeArmor_Light=0;GenInfGen_HumanArmor_None=200;GenInvulnerableArmor_Heavy=1;GenQuadCannonArmor_Medium=0;GenStingerSiteArmor_Heavy=100;GenStructureArmorInternetCenter_Heavy=0;GenStructureArmorTough_Concrete=0;GenStructureArmorTough_Wood=0;GenStructureArmor_Concrete=0;GenStructureArmor_Heavy=0;GenStructureArmor_Wood=0;GenTankArmor_Heavy=0;GenTankArmor_Light=0;GenTankArmor_Medium=0;GenToxinTruckArmor_Light=0;GenTruckArmor_Heavy=0;GenTruckArmor_Light=0;GenTruckArmor_Medium=0")]),
			new("gla_jarmenkell", "gla_kellsniper", "Infantry, LoadedVehicle, SniperPassThrough", "gla_battlebus", 48000,
				"Chronobeamable, DriverKill, Ground, IronCurtainable, LoadedVehicle, Magnefreezable, MindControl, SquidGrab, TerrorDronable, Vehicle, VehicleDisguise, blindable, bloodlust_target, corrodible, haste_target, ivanattachable, lockable, snareable", ["Heavy", "GenBattleBusTruckArmor_Heavy"], 1,
				[new("1Dam", 21600, "Infantry", "Flak=200;None=200;Wood=0;GenAirplaneArmor_Light=0;GenAntiAirVehicle_Light=0;GenAntiAirVehicle_Medium=0;GenAvengerArmor_Heavy=0;GenBaseDefenseArmor_Heavy=0;GenBattleBusTruckArmor_Heavy=0;GenChinookArmor_Heavy=0;GenChinookArmor_Light=0;GenComancheArmor_Light=0;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=100;GenInvulnerableArmor_Heavy=1;GenStingerSiteArmor_Heavy=100;GenStructureArmorInternetCenter_Heavy=0;GenStructureArmorTough_Concrete=0;GenStructureArmor_Concrete=0;GenStructureArmor_Heavy=0;GenTankArmor_Heavy=0;GenTankArmor_Light=0;GenTankArmor_Medium=0;GenToxinTruckArmor_Light=0;GenTruckArmor_Heavy=0;GenTruckArmor_Light=0;GenTruckArmor_Medium=0;GenHazMatHumanArmor_Flak=100;GenHazMatHumanArmor_None=100;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=0;GenInfGen_HumanArmor_None=100;GenQuadCannonArmor_Medium=0"),
				 new("2Clear", 12500, "LoadedVehicle", "GenAirplaneArmor_Light=0;GenAntiAirVehicle_Medium=0;GenAvengerArmor_Heavy=0;GenBaseDefenseArmor_Heavy=0;GenBattleBusTruckArmor_Heavy=0;GenChinookArmor_Heavy=0;GenChinookArmor_Light=0;GenComancheArmor_Light=0;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=100;GenHazMatHumanArmor_Flak=200;GenHazMatHumanArmor_None=200;GenHumanArmor_Flak=200;GenHumanArmor_None=200;GenHumveeArmor_Light=0;GenInfGen_HumanArmor_None=200;GenInvulnerableArmor_Heavy=1;GenQuadCannonArmor_Medium=0;GenStingerSiteArmor_Heavy=100;GenStructureArmorInternetCenter_Heavy=0;GenStructureArmorTough_Concrete=0;GenStructureArmorTough_Wood=0;GenStructureArmor_Concrete=0;GenStructureArmor_Heavy=0;GenStructureArmor_Wood=0;GenTankArmor_Heavy=0;GenTankArmor_Light=0;GenTankArmor_Medium=0;GenToxinTruckArmor_Light=0;GenTruckArmor_Heavy=0;GenTruckArmor_Light=0;GenTruckArmor_Medium=0")]),
			new("china_dragontank", "china_dragonflamer", "Ground, Water", "china_leangdragontank", 31000,
				"Chronobeamable, DriverKill, Ground, IronCurtainable, Magnefreezable, MindControl, SquidGrab, Tank, TerrorDronable, Vehicle, VehicleDisguise, blindable, bloodlust_target, corrodible, haste_target, ivanattachable, lockable, snareable", ["Medium", "GenDragonTankArmor_Medium"], 2,
				[new("1Dam", 1200, "", "None=150;Light=100;Medium=30;Heavy=20;Wood=50;Concrete=50;Flak=150;GenAirplaneArmor_Light=100;GenAntiAirVehicle_Medium=333;GenAvengerArmor_Heavy=500;GenBaseDefenseArmor_Heavy=250;GenBattleBusTruckArmor_Heavy=250;GenChinookArmor_Heavy=250;GenChinookArmor_Light=50;GenComancheArmor_Light=100;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=250;GenHazMatHumanArmor_Flak=17;GenHazMatHumanArmor_None=17;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=50;GenInfGen_HumanArmor_None=100;GenInvulnerableArmor_Heavy=5;GenQuadCannonArmor_Medium=167;GenStingerSiteArmor_Heavy=250;GenStructureArmorInternetCenter_Heavy=250;GenStructureArmorTough_Concrete=100;GenStructureArmorTough_Wood=100;GenStructureArmor_Concrete=100;GenStructureArmor_Heavy=250;GenStructureArmor_Wood=100;GenTankArmor_Heavy=125;GenTankArmor_Light=25;GenTankArmor_Medium=83;GenToxinTruckArmor_Light=100;GenTruckArmor_Heavy=500;GenTruckArmor_Light=100;GenTruckArmor_Medium=333"),
				 new("2Clear", 500, "Garrisoned", "Medium=25;Wood=50;Heavy=25;None=150;Concrete=50;Flak=150;GenAirplaneArmor_Light=100;GenAntiAirVehicle_Medium=400;GenAvengerArmor_Heavy=400;GenBaseDefenseArmor_Heavy=200;GenBattleBusTruckArmor_Heavy=200;GenChinookArmor_Heavy=200;GenChinookArmor_Light=50;GenComancheArmor_Light=100;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=200;GenHazMatHumanArmor_Flak=17;GenHazMatHumanArmor_None=17;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=50;GenInfGen_HumanArmor_None=100;GenInvulnerableArmor_Heavy=4;GenQuadCannonArmor_Medium=200;GenStingerSiteArmor_Heavy=200;GenStructureArmorInternetCenter_Heavy=200;GenStructureArmorTough_Concrete=100;GenStructureArmorTough_Wood=100;GenStructureArmor_Concrete=100;GenStructureArmor_Heavy=200;GenStructureArmor_Wood=100;GenTankArmor_Heavy=100;GenTankArmor_Light=25;GenTankArmor_Medium=100;GenToxinTruckArmor_Light=100;GenTruckArmor_Heavy=400;GenTruckArmor_Light=100;GenTruckArmor_Medium=400"),
				 new("2Sec", 120, "", "None=150;Light=100;Medium=30;Heavy=20;Wood=50;Concrete=50;Flak=150;GenAirplaneArmor_Light=100;GenAntiAirVehicle_Medium=333;GenAvengerArmor_Heavy=500;GenBaseDefenseArmor_Heavy=250;GenBattleBusTruckArmor_Heavy=250;GenChinookArmor_Heavy=250;GenChinookArmor_Light=50;GenComancheArmor_Light=100;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=250;GenHazMatHumanArmor_Flak=17;GenHazMatHumanArmor_None=17;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=50;GenInfGen_HumanArmor_None=100;GenInvulnerableArmor_Heavy=5;GenQuadCannonArmor_Medium=167;GenStingerSiteArmor_Heavy=250;GenStructureArmorInternetCenter_Heavy=250;GenStructureArmorTough_Concrete=100;GenStructureArmorTough_Wood=100;GenStructureArmor_Concrete=100;GenStructureArmor_Heavy=250;GenStructureArmor_Wood=100;GenTankArmor_Heavy=125;GenTankArmor_Light=25;GenTankArmor_Medium=83;GenToxinTruckArmor_Light=100;GenTruckArmor_Heavy=500;GenTruckArmor_Light=100;GenTruckArmor_Medium=333")]),
			new("china_dragontank", "china_dragonfirestorm", "Ground, Water", "china_leangdragontank", 31000,
				"Chronobeamable, DriverKill, Ground, IronCurtainable, Magnefreezable, MindControl, SquidGrab, Tank, TerrorDronable, Vehicle, VehicleDisguise, blindable, bloodlust_target, corrodible, haste_target, ivanattachable, lockable, snareable", ["Medium", "GenDragonTankArmor_Medium"], 2,
				[new("1Dam", 1200, "", "None=150;Light=100;Medium=30;Heavy=20;Wood=50;Concrete=50;Flak=150;GenAirplaneArmor_Light=100;GenAntiAirVehicle_Medium=333;GenAvengerArmor_Heavy=500;GenBaseDefenseArmor_Heavy=250;GenBattleBusTruckArmor_Heavy=250;GenChinookArmor_Heavy=250;GenChinookArmor_Light=50;GenComancheArmor_Light=100;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=250;GenHazMatHumanArmor_Flak=17;GenHazMatHumanArmor_None=17;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=50;GenInfGen_HumanArmor_None=100;GenInvulnerableArmor_Heavy=5;GenQuadCannonArmor_Medium=167;GenStingerSiteArmor_Heavy=250;GenStructureArmorInternetCenter_Heavy=250;GenStructureArmorTough_Concrete=100;GenStructureArmorTough_Wood=100;GenStructureArmor_Concrete=100;GenStructureArmor_Heavy=250;GenStructureArmor_Wood=100;GenTankArmor_Heavy=125;GenTankArmor_Light=25;GenTankArmor_Medium=83;GenToxinTruckArmor_Light=100;GenTruckArmor_Heavy=500;GenTruckArmor_Light=100;GenTruckArmor_Medium=333"),
				 new("2Clear", 500, "Garrisoned", "Medium=25;Wood=50;Heavy=25;None=150;Concrete=50;Flak=150;GenAirplaneArmor_Light=100;GenAntiAirVehicle_Medium=400;GenAvengerArmor_Heavy=400;GenBaseDefenseArmor_Heavy=200;GenBattleBusTruckArmor_Heavy=200;GenChinookArmor_Heavy=200;GenChinookArmor_Light=50;GenComancheArmor_Light=100;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=200;GenHazMatHumanArmor_Flak=17;GenHazMatHumanArmor_None=17;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=50;GenInfGen_HumanArmor_None=100;GenInvulnerableArmor_Heavy=4;GenQuadCannonArmor_Medium=200;GenStingerSiteArmor_Heavy=200;GenStructureArmorInternetCenter_Heavy=200;GenStructureArmorTough_Concrete=100;GenStructureArmorTough_Wood=100;GenStructureArmor_Concrete=100;GenStructureArmor_Heavy=200;GenStructureArmor_Wood=100;GenTankArmor_Heavy=100;GenTankArmor_Light=25;GenTankArmor_Medium=100;GenToxinTruckArmor_Light=100;GenTruckArmor_Heavy=400;GenTruckArmor_Light=100;GenTruckArmor_Medium=400"),
				 new("2Sec", 120, "", "None=150;Light=100;Medium=30;Heavy=20;Wood=50;Concrete=50;Flak=150;GenAirplaneArmor_Light=100;GenAntiAirVehicle_Medium=333;GenAvengerArmor_Heavy=500;GenBaseDefenseArmor_Heavy=250;GenBattleBusTruckArmor_Heavy=250;GenChinookArmor_Heavy=250;GenChinookArmor_Light=50;GenComancheArmor_Light=100;GenDragonTankArmor_Medium=0;GenFireBaseArmor_Heavy=250;GenHazMatHumanArmor_Flak=17;GenHazMatHumanArmor_None=17;GenHumanArmor_Flak=100;GenHumanArmor_None=100;GenHumveeArmor_Light=50;GenInfGen_HumanArmor_None=100;GenInvulnerableArmor_Heavy=5;GenQuadCannonArmor_Medium=167;GenStingerSiteArmor_Heavy=250;GenStructureArmorInternetCenter_Heavy=250;GenStructureArmorTough_Concrete=100;GenStructureArmorTough_Wood=100;GenStructureArmor_Concrete=100;GenStructureArmor_Heavy=250;GenStructureArmor_Wood=100;GenTankArmor_Heavy=125;GenTankArmor_Light=25;GenTankArmor_Medium=83;GenToxinTruckArmor_Light=100;GenTruckArmor_Heavy=500;GenTruckArmor_Light=100;GenTruckArmor_Medium=333")]),
			new("usa_avenger", "usa_avengerpdlaser", "Ground, Air, Missile, BulletAS, BallisticMissile", "usa_raptor", 19000,
				"Air, Aircraft, IronCurtainable, Magnefreezable, TerrorDronable, blindable, bloodlust_target, corrodible, haste_target, ivanattachable, lockable, snareable", ["Light", "GenAirplaneArmor_Light"], 0,
				[new("1Dam", 1, "Ground, Water", "")])
		];

		[Test]
		public void JarmenKellsSniperDoesNothingToLoadedVehicles() => Check("gla_kellsniper");

		[Test]
		public void DragonTankFlamesDoNothingToADragonTank() => Check("china_dragonflamer", "china_dragonfirestorm");

		// No row of 0 is involved: the laser's one damaging warhead reaches ground and water only.
		[Test]
		public void AvengerPointLaserDoesNothingToAircraft() => Check("usa_avengerpdlaser");

		static void Check(params string[] weapons)
		{
			foreach (var c in Cases.Where(c => weapons.Contains(c.Weapon)))
			{
				foreach (var withTables in new[] { false, true })
				{
					var on = $"{c.Weapon} on {c.Victim} {(withTables ? "with" : "without")} the tables";
					var scene = new Scene(withTables ? Rows : null, c.Weapon);
					var shooter = scene.Actor(c.Shooter, 1);
					var victim = scene.Actor(c.Victim, c.Health);
					foreach (var armor in c.Armors)
						scene.Armor(victim, armor);

					var heads = c.Heads.Select(h => (h.Name, Warhead: Warhead(h))).ToArray();
					scene.Gun(c.WeaponValidTargets, [.. heads.Select(h => h.Warhead)]);

					var types = Types(c.Types);
					Assert.That(scene.Weapon.IsValidTarget(types), Is.True, on + ": the weapon itself takes this target");

					var reaching = heads.Where(h => Reaches(h.Warhead, types)).ToArray();
					Assert.That(reaching.Length, Is.EqualTo(c.WarheadsThatReach), on);
					foreach (var (name, warhead) in reaching)
					{
						Assert.That(Scene.Hit(warhead, victim, shooter, scene.Weapon), Is.Zero, $"{on}: {name} damage");
						Assert.That(warhead.TargetingVersus(victim, Scene.Shape()).Numerator, Is.EqualTo(BigInteger.Zero), $"{on}: {name} target score");
					}
				}
			}
		}

		static BitSet<TargetableType> Types(string names) => new(names.Split(", ", StringSplitOptions.RemoveEmptyEntries));

		static SpreadDamageWarhead Warhead(Head head)
		{
			var warhead = new SpreadDamageWarhead();
			Set(warhead, "Damage", head.Damage);
			Set(warhead, "Versus", head.Versus.Split(';', StringSplitOptions.RemoveEmptyEntries)
				.Select(x => x.Split('=')).ToDictionary(x => x[0], x => int.Parse(x[1])).ToFrozenDictionary());
			if (head.ValidTargets.Length > 0)
				Set(warhead, "ValidTargets", Types(head.ValidTargets));

			(warhead as IRulesetLoaded<WeaponInfo>)?.RulesetLoaded(null, null);
			return warhead;
		}

		static bool Reaches(DamageWarhead warhead, BitSet<TargetableType> types) =>
			(bool)typeof(OpenRA.Mods.Common.Warheads.Warhead).GetMethod("IsValidTarget", BindingFlags.Instance | BindingFlags.NonPublic)
				.Invoke(warhead, [types]);

		sealed class Recorder : IHealth
		{
			public int Total;
			public int HP => 1;
			public int MaxHP => 1;
			public int DisplayHP => 1;
			public bool IsDead => false;
			public DamageState DamageState => DamageState.Undamaged;
			public void InflictDamage(Actor self, Actor attacker, Damage damage, bool ignoreModifiers) => Total += damage.Value;
			public void Kill(Actor self, Actor attacker, BitSet<DamageType> damageTypes) { }
		}

		/// <summary>A bare world filled in by reflection, as in UnifiedBalanceWarheadTest.</summary>
		sealed class Scene
		{
			readonly World world;
			readonly object traits;
			readonly WeaponInfo gun = (WeaponInfo)RuntimeHelpers.GetUninitializedObject(typeof(WeaponInfo));
			uint id = 1;

			public Scene(string rows, string weapon)
			{
				traits = Activator.CreateInstance(typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true), true);
				world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
				var rules = (Ruleset)RuntimeHelpers.GetUninitializedObject(typeof(Ruleset));
				Set(rules, "Weapons", new Dictionary<string, WeaponInfo> { { weapon, gun } });
				var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				Set(map, "Rules", rules);
				Set(world, "Map", map);
				Set(world, "TraitDict", traits);
				var worldActor = Actor("world", 0);
				Set(world, "WorldActor", worldActor);
				if (rows == null)
					return;

				var info = new UnifiedBalanceTablesInfo();
				Set(info, "Data", UnifiedBalanceTable.Parse(rows));
				Add(worldActor, new UnifiedBalanceTables(info));
			}

			public WeaponInfo Weapon => gun;

			public Actor Actor(string name, int health)
			{
				var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
				var healthInfo = new HealthInfo();
				Set(healthInfo, "HP", health);
				Set(actor, "World", world);
				Set(actor, "Info", health > 0 ? new ActorInfo(name, healthInfo) : new ActorInfo(name));
				Set(actor, "ActorID", id++);
				Set(actor, "health", new Recorder());
				return actor;
			}

			public void Armor(Actor actor, string type)
			{
				var info = new ArmorInfo();
				Set(info, "Type", type);
				var armor = new Armor(info);
				Set(armor, "IsTraitDisabled", false);
				Add(actor, armor);
			}

			public void Gun(string validTargets, IWarhead[] warheads)
			{
				Set(gun, "Warheads", ImmutableArray.Create(warheads));
				Set(gun, "ValidTargets", Types(validTargets));
			}

			public static HitShape Shape()
			{
				var shape = (HitShape)RuntimeHelpers.GetUninitializedObject(typeof(HitShape));
				Set(shape, "Info", new HitShapeInfo());
				return shape;
			}

			/// <summary>A direct hit, falloff 100.</summary>
			public static int Hit(DamageWarhead warhead, Actor victim, Actor shooter, WeaponInfo weapon)
			{
				var args = new WarheadArgs { Weapon = weapon, SourceActor = shooter, ImpactPosition = WPos.Zero, DamageModifiers = [] };
				var health = (Recorder)Get(victim, "health");
				var before = health.Total;
				warhead.GetType().GetMethod("InflictDamage", BindingFlags.Instance | BindingFlags.NonPublic, null,
					[typeof(Actor), typeof(Actor), typeof(HitShape), typeof(WarheadArgs)], null).Invoke(warhead, [victim, shooter, Shape(), args]);
				return health.Total - before;
			}

			void Add(Actor actor, object trait) =>
				traits.GetType().GetMethod("AddTrait", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(traits, [actor, trait]);
		}

		static FieldInfo Field(object target, string name)
		{
			const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
			for (var type = target.GetType(); type != null; type = type.BaseType)
			{
				var field = type.GetField(name, Flags) ?? type.GetField($"<{name}>k__BackingField", Flags);
				if (field != null)
					return field;
			}

			throw new MissingFieldException(target.GetType().Name, name);
		}

		static void Set(object target, string name, object value) => Field(target, name).SetValue(target, value);

		static object Get(object target, string name) => Field(target, name).GetValue(target);
	}
}
