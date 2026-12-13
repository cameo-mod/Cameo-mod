#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class BotUnitRolesTest
	{
		// The bands a real ruleset resolves to are irrelevant here: the tests pin
		// the classifier's behaviour at fixed cuts (hp 60th, speed 75th, cost 50th).
		const int HpCut = 500;
		const int SpeedCut = 80;
		const int CostCut = 700;

		static BotUnitRoles.RoleFacts Ground(int hp = 0, int speed = 0, int cost = 0, int range = 0) =>
			new() { Mobile = true, Attacks = true, Health = hp, Speed = speed, Cost = cost, MaxRange = range };

		static HashSet<string> Classify(BotUnitRoles.RoleFacts f) =>
			BotUnitRoles.ClassifyRoles(f, HpCut, SpeedCut, CostCut);

		[Test]
		public void FrontlineNeedsHitpointsBelowArtilleryRange()
		{
			var tank = Ground(hp: 800, speed: 60, cost: 900, range: 5 * 1024);
			Assert.That(Classify(tank), Is.EquivalentTo(new[] { BotUnitRole.Frontline }));

			// A durable platform at artillery range is artillery, not frontline.
			var gun = Ground(hp: 800, speed: 30, cost: 1200, range: BotTargetTags.ArtilleryMinRange + 1);
			var roles = Classify(gun);
			Assert.That(roles, Does.Contain(BotUnitRole.Artillery));
			Assert.That(roles, Does.Not.Contain(BotUnitRole.Frontline));
		}

		[Test]
		public void FastFragileAttackersAreSkirmishers()
		{
			var buggy = Ground(hp: 100, speed: 110, cost: 400, range: 5 * 1024);
			Assert.That(Classify(buggy), Is.EquivalentTo(new[] { BotUnitRole.Skirmisher }));
		}

		[Test]
		public void AntiAirAndAntiSpecialisationComeFromWeapons()
		{
			var aa = Ground(hp: 800, speed: 60, cost: 900, range: 5 * 1024);
			aa.CanHitAir = true;
			Assert.That(Classify(aa), Is.EquivalentTo(new[] { BotUnitRole.Frontline, BotUnitRole.AntiAir }));

			// Explicit type targeting covers what a shared armour ladder cannot say:
			// declaring Infantry but not Vehicle is anti-infantry even at equal Versus.
			var flak = Ground(hp: 200, speed: 60, cost: 400, range: 5 * 1024);
			flak.HitsInfantryType = true;
			var flakRoles = Classify(flak);
			Assert.That(flakRoles, Does.Contain(BotUnitRole.AntiInfantry));
			Assert.That(flakRoles, Does.Not.Contain(BotUnitRole.AntiArmour));

			// InvalidTargets: Infantry marks an anti-armour weapon (100mm cannons).
			var cannon = Ground(hp: 800, speed: 60, cost: 900, range: 5 * 1024);
			cannon.CantHitInfantry = true;
			cannon.HitsVehicleType = true;
			Assert.That(Classify(cannon), Does.Contain(BotUnitRole.AntiArmour));

			// The pooled-Versus signal: a specialist lead over the other class.
			var at = Ground(hp: 800, speed: 60, cost: 900, range: 5 * 1024);
			at.VersusVehicle = 150;
			at.VersusInfantry = 30;
			Assert.That(Classify(at), Does.Contain(BotUnitRole.AntiArmour));
		}

		[Test]
		public void AircraftSplitIntoGunshipFighterBomber()
		{
			var heli = new BotUnitRoles.RoleFacts { Aircraft = true, Attacks = true, VTOL = true, CanHitGround = true };
			Assert.That(Classify(heli), Is.EquivalentTo(new[] { BotUnitRole.Gunship }));

			var jet = new BotUnitRoles.RoleFacts { Aircraft = true, Attacks = true, CanHitAir = true };
			Assert.That(Classify(jet), Is.EquivalentTo(new[] { BotUnitRole.Fighter }));

			var bomber = new BotUnitRoles.RoleFacts { Aircraft = true, Attacks = true, CanHitGround = true };
			Assert.That(Classify(bomber), Is.EquivalentTo(new[] { BotUnitRole.Bomber }));
		}

		[Test]
		public void SupportTransportScoutAndBuildingTags()
		{
			var medic = new BotUnitRoles.RoleFacts { Mobile = true, CanHeal = true };
			Assert.That(Classify(medic), Is.EquivalentTo(new[] { BotUnitRole.Support }));

			var apc = Ground(hp: 500, speed: 60, cost: 500);
			apc.Cargo = true;
			var apcRoles = Classify(apc);
			Assert.That(apcRoles, Does.Contain(BotUnitRole.Transport));
			Assert.That(apcRoles, Does.Contain(BotUnitRole.Frontline));

			var zeppelin = new BotUnitRoles.RoleFacts { Aircraft = true, Cargo = true };
			Assert.That(Classify(zeppelin), Is.EquivalentTo(new[] { BotUnitRole.AirTransport }));

			// Scout: fast, cheap, reveals shroud — needs all three.
			var scout = new BotUnitRoles.RoleFacts { Mobile = true, Reveals = true, Speed = 120, Cost = 200 };
			Assert.That(Classify(scout), Is.EquivalentTo(new[] { BotUnitRole.Scout }));
			var pricey = new BotUnitRoles.RoleFacts { Mobile = true, Reveals = true, Speed = 120, Cost = 5000 };
			Assert.That(Classify(pricey), Is.Empty);

			// Buildings carry the strike tags, never squad roles.
			var reactor = new BotUnitRoles.RoleFacts { Building = true, PowerAmount = 100 };
			Assert.That(Classify(reactor), Is.EquivalentTo(new[] { BotUnitRole.Power }));
			var turret = new BotUnitRoles.RoleFacts { Building = true, Attacks = true };
			Assert.That(Classify(turret), Is.EquivalentTo(new[] { BotUnitRole.Defence }));
			var lab = new BotUnitRoles.RoleFacts { Building = true, GivesTech = true };
			Assert.That(Classify(lab), Is.EquivalentTo(new[] { BotUnitRole.Tech }));
		}

		[Test]
		public void PrimaryRoleClaimsSpecialistsBeforeFrontline()
		{
			// A mobile AA tank (frontline + anti_air) counts as anti_air.
			Assert.That(BotUnitRoles.PrimaryRole(new HashSet<string> { BotUnitRole.Frontline, BotUnitRole.AntiAir }),
				Is.EqualTo(BotUnitRole.AntiAir));

			// A dual-role Orca (fighter + gunship) counts as fighter — the gunship
			// share cannot be relieved by picking it.
			Assert.That(BotUnitRoles.PrimaryRole(new HashSet<string> { BotUnitRole.Fighter, BotUnitRole.Gunship }),
				Is.EqualTo(BotUnitRole.Fighter));

			Assert.That(BotUnitRoles.PrimaryRole(new HashSet<string> { BotUnitRole.Frontline }),
				Is.EqualTo(BotUnitRole.Frontline));

			// Unroled or non-combat roles yield no primary.
			Assert.That(BotUnitRoles.PrimaryRole(new HashSet<string>()), Is.Null);
			Assert.That(BotUnitRoles.PrimaryRole(null), Is.Null);
			Assert.That(BotUnitRoles.PrimaryRole(new HashSet<string> { "harvester" }), Is.Null);
		}

		// TEMPLATE-ROLES-01 item 1: the tech role is behind tech_by_requirement. Off = the name test, unchanged.
		[Test]
		public void TechByNameIsTheOldTestAndTheHostRuleIsBehindTheSwitch()
		{
			Assert.That(BotUnitRoles.GrantsTech("tech_center"), Is.True, "off: a tech-named prerequisite is tech");
			Assert.That(BotUnitRoles.GrantsTech("radar"), Is.False, "off: a name without the marker is not tech");
		}

		[Test]
		public void RequiredNamesAreTheRequirementsNotTheConditions()
		{
			var names = BotUnitRoles.RequiredPrerequisiteNames(new[] { "radar", "!tech_center", "~hidden", "" });
			Assert.That(names, Is.EquivalentTo(new[] { "radar", "hidden" }), "a '~' entry is hidden but still required; a '!' entry is a condition");
		}

		// TECH-DEF-01 fixtures run on the real queue categories: QueueCategoryCA.ClassifyQueues over the buildable facts. Research and Upgrades are upgrade
		// queues; Vehicle, Aircraft, Infantry and Defence are unit or building queues.
		static readonly QueueCategoryCA.BuildableFacts LabFacts = new(false, false, false, false);
		static readonly QueueCategoryCA.BuildableFacts VehicleFacts = new(true, false, false, false);
		static readonly QueueCategoryCA.BuildableFacts PlaneFacts = new(false, true, false, false);
		static readonly QueueCategoryCA.BuildableFacts FootFacts = new(true, false, false, true);
		static readonly QueueCategoryCA.BuildableFacts WallFacts = new(false, false, true, false);

		static readonly IReadOnlyDictionary<string, QueueCategoryCA.Category> Categories = QueueCategoryCA.ClassifyQueues(new (string Queue, QueueCategoryCA.BuildableFacts Facts)[]
		{
			("Research", LabFacts), ("Upgrades", LabFacts), ("Vehicle", VehicleFacts), ("Aircraft", PlaneFacts), ("RAAircraft", PlaneFacts),
			("Infantry", FootFacts), ("Defence", WallFacts),
		});

		static IReadOnlyDictionary<string, int> Gates(string[] buildings, IReadOnlyDictionary<string, string[]> grants,
			IReadOnlyDictionary<string, string[]> produced, IReadOnlyDictionary<string, string[]> requires) =>
			BotUnitRoles.TechGateCounts(buildings, grants, produced, requires, Categories);

		// TECH-DEF-01 fixture 1 (RA2 Allies, Fable design table): the battle lab hosts Research and gates a unit, so it is tech. The air force HQ hosts Aircraft as well
		// as Upgrades, so it fails H. The service depot and the chronosphere host no queue, so they fail H whatever requires them (the F2 case).
		[Test]
		public void RA2AlliesBattleLabIsTechAndTheMixedAndQueuelessBuildingsAreNot()
		{
			var buildings = new[] { "battlelab", "airforcecommandhq", "servicedepot", "chronosphere", "spysatelliteuplink" };
			var grants = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["battlelab"] = new[] { "battlelab" },
				["airforcecommandhq"] = new[] { "airforcecommandhq" },
				["servicedepot"] = new[] { "servicedepot" },
				["chronosphere"] = new[] { "chronosphere" },
				["spysatelliteuplink"] = new[] { "spysatelliteuplink" },
			};
			var produced = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["battlelab"] = new[] { "Research" },
				["airforcecommandhq"] = new[] { "Aircraft", "RAAircraft", "Upgrades" },
				["spysatelliteuplink"] = new[] { "Research" },
			};
			var requires = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["ally_tank"] = new[] { "battlelab" },
				["ally_jet"] = new[] { "airforcecommandhq" },
				["chrono_tank"] = new[] { "chronosphere" },
				["dogfighter"] = new[] { "servicedepot" },
			};
			var gates = Gates(buildings, grants, produced, requires);
			Assert.That(gates.Keys, Is.EquivalentTo(new[] { "battlelab" }));
			Assert.That(gates["battlelab"], Is.EqualTo(1));
			Assert.That(gates.ContainsKey("spysatelliteuplink"), Is.False, "a research host that gates nothing is not tech (T1: kills a requirers.Count > 0 mutation)");
		}

		// TECH-DEF-01 T2 (Fable 84acb54f): the non-building filter. A building that requires a granted name is not a gate requirer; only non-building buildables count.
		[Test]
		public void ABuildingThatRequiresAGrantedNameIsNotAGateRequirer()
		{
			var buildings = new[] { "battlelab", "warfactory" };
			var grants = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["battlelab"] = new[] { "battlelab" },
				["warfactory"] = new[] { "warfactory" },
			};
			var produced = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["battlelab"] = new[] { "Research" },
			};
			var requires = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["ally_tank"] = new[] { "battlelab" },
				["warfactory"] = new[] { "battlelab" },
			};
			var gates = Gates(buildings, grants, produced, requires);
			Assert.That(gates["battlelab"], Is.EqualTo(1), "the building warfactory requires the lab, but only the non-building tank counts");
		}

		// TECH-DEF-01 fixture 2 (RA2 Soviets): the battle lab (Research), the radar (Upgrades) and the industrial plant (Research) are tech. The reactor hosts no
		// queue and fails H; the war factory hosts Vehicle and fails H even though a unit requires it. The gate count orders the lab above the radar.
		[Test]
		public void SovietsResearchHostsAndRadarAreTechAndAUnitFactoryIsNot()
		{
			var buildings = new[] { "battlelab", "radar", "industrialplant", "nuclearreactor", "warfactory", "servicedepot" };
			var grants = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["battlelab"] = new[] { "battlelab" },
				["radar"] = new[] { "radar" },
				["industrialplant"] = new[] { "industrialplant" },
				["nuclearreactor"] = new[] { "nuclearreactor" },
				["warfactory"] = new[] { "warfactory" },
				["servicedepot"] = new[] { "servicedepot" },
			};
			var produced = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["battlelab"] = new[] { "Research" },
				["radar"] = new[] { "Upgrades" },
				["industrialplant"] = new[] { "Research" },
				["warfactory"] = new[] { "Vehicle" },
			};
			var requires = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["tesla_tank"] = new[] { "battlelab" },
				["soviet_tank"] = new[] { "battlelab" },
				["terror_drone"] = new[] { "radar" },
				["conscript"] = new[] { "industrialplant" },
				["rhino"] = new[] { "warfactory" },
				["superweapon"] = new[] { "nuclearreactor" },
			};
			var gates = Gates(buildings, grants, produced, requires);
			Assert.That(gates.Keys, Is.EquivalentTo(new[] { "battlelab", "radar", "industrialplant" }));
			Assert.That(gates["battlelab"], Is.EqualTo(2), "two tanks require the lab");
			Assert.That(gates["battlelab"], Is.GreaterThan(gates["radar"]), "within-faction order: the lab above the radar; no tier cut");
			Assert.That(gates.ContainsKey("warfactory"), Is.False, "a unit factory hosts Vehicle, so it fails H");
			Assert.That(gates.ContainsKey("nuclearreactor"), Is.False, "no Production, so it fails H although a unit requires what it grants");
		}

		// TECH-DEF-01 fixture 3: two factions share a power plant. Each research host is judged by its own requirers; the shared plant (no Production) is not tech,
		// and the requirers of the plant do not make it a host.
		[Test]
		public void TwoFactionsAreEachJudgedByTheirOwnRequirers()
		{
			var buildings = new[] { "powerplant", "a_techcenter", "b_techcenter" };
			var grants = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["powerplant"] = new[] { "anypower" },
				["a_techcenter"] = new[] { "a_tc" },
				["b_techcenter"] = new[] { "b_tc" },
			};
			var produced = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["a_techcenter"] = new[] { "Research" },
				["b_techcenter"] = new[] { "Research" },
			};
			var requires = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["a_tank"] = new[] { "a_tc" },
				["b_tank"] = new[] { "b_tc" },
				["a_barracks"] = new[] { "anypower" },
				["b_barracks"] = new[] { "anypower" },
			};
			var gates = Gates(buildings, grants, produced, requires);
			Assert.That(gates.Keys, Is.EquivalentTo(new[] { "a_techcenter", "b_techcenter" }));
			Assert.That(gates["a_techcenter"], Is.EqualTo(1));
			Assert.That(gates["b_techcenter"], Is.EqualTo(1));
		}

		// TECH-DEF-01 F3 (Orchestrator 12-13): the answer is direct edges only, so the visit order cannot change it.
		[Test]
		public void TheHostAnswerDoesNotDependOnTheVisitOrder()
		{
			var grants = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["battlelab"] = new[] { "battlelab" },
				["radar"] = new[] { "radar" },
				["industrialplant"] = new[] { "industrialplant" },
			};
			var produced = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["battlelab"] = new[] { "Research" },
				["radar"] = new[] { "Upgrades" },
				["industrialplant"] = new[] { "Research" },
			};
			var requires = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["tesla_tank"] = new[] { "battlelab" },
				["terror_drone"] = new[] { "radar" },
				["conscript"] = new[] { "industrialplant" },
			};
			var forward = Gates(new[] { "battlelab", "radar", "industrialplant" }, grants, produced, requires);
			var reverse = Gates(new[] { "industrialplant", "radar", "battlelab" }, grants, produced, requires);
			Assert.That(reverse, Is.EquivalentTo(forward));
		}

		// TECH-DEF-01 fail closed: a host with no produced queue, or with a queue no buildable lists, is not a research host.
		[Test]
		public void AHostWithNoQueueOrAnUnknownQueueFailsClosed()
		{
			Assert.That(BotUnitRoles.IsResearchHost(Array.Empty<string>(), Categories), Is.False, "no produced queue");
			Assert.That(BotUnitRoles.IsResearchHost(new[] { "Research", "NoSuchQueue" }, Categories), Is.False, "a queue no buildable lists fails H");
			Assert.That(BotUnitRoles.IsResearchHost(new[] { "Research", "Upgrades" }, Categories), Is.True, "every queue is an upgrade queue");
			Assert.That(BotUnitRoles.IsResearchHost(new[] { "Research", "Vehicle" }, Categories), Is.False, "one unit queue fails H");
		}

		[Test]
		public void TheLogShowsTheMapTheOwnerReads()
		{
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Contain("var active = TechOn ? Info.ByRequirement : Info.ByName;"));
		}

		[Test]
		public void TheTechSwitchIsReadAndOffByDefault()
		{
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Contain("public readonly bool TechByRequirement = false;"));
			Assert.That(u, Does.Contain("BuildRoleMap(rules, byRequirement)"));
			Assert.That(u, Does.Contain("Collect(a, rules, infantryArmors, vehicleArmors, techHosts.Contains(a.Name))"));
		}

		// TECH-DEF-01 deletes the dead height code: PrereqHeights and its Tarjan pass, TopTierBuildings, TechTier, ProvidersOf and TechTopTiers.
		[Test]
		public void TheDeadHeightAndTopTierCodeIsGone()
		{
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Not.Contain("TechTopTiers"));
			Assert.That(u, Does.Not.Contain("PrereqHeights"));
			Assert.That(u, Does.Not.Contain("TopTierBuildings"));
			Assert.That(u, Does.Not.Contain("TechTier("));
			Assert.That(u, Does.Not.Contain("ProvidersOf"));
		}

		// A declared tech role stays authoritative: the host map only fills actors the declared roles left unroled.
		[Test]
		public void ADeclaredTechRoleStaysAuthoritativeAndTheHostMapOnlyFillsGaps()
		{
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Contain("if (!actorRoles.TryGetValue(kv.Key, out var existing) || existing.Count == 0)"));
			Assert.That(u, Does.Contain("TechGateCounts(rules).Keys.ToFrozenSet(StringComparer.Ordinal)"));
		}

		// TEMPLATE-ROLES-01 arm-all: the switch is armed on one instance; the ablation is its off path.
		[Test]
		public void TheTechArmIsOnOneInstanceWithTheAblationAsItsOffPath()
		{
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Contain("ByRequirement = TechByRequirement ? MapSet(rules, info, true) : ByName;"));
			Assert.That(u, Does.Contain("ablateTechRequirement.Off(owner, AblationIds.TechByRequirement)"));
			Assert.That(u, Does.Contain("var statistics = BotUnitRoles.BuildRoleMap(rules, byRequirement);"));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
	}
}
