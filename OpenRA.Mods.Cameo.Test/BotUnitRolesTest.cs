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

		// TEMPLATE-ROLES-01 item 1: the tech role is trait-derived behind tech_by_requirement. Off = the name test, unchanged.
		[Test]
		public void TechByNameIsTheOldTestAndByRequirementIsTheTraitRule()
		{
			var none = FrozenSet<string>.Empty;
			var radar = new[] { "radar" }.ToFrozenSet();
			Assert.That(BotUnitRoles.GrantsTech("tech_center", none, false), Is.True, "off: a tech-named prerequisite is tech");
			Assert.That(BotUnitRoles.GrantsTech("radar", none, false), Is.False, "off: a name without the marker is not tech");
			Assert.That(BotUnitRoles.GrantsTech("radar", radar, true), Is.True, "on: a prerequisite some buildable requires");
			Assert.That(BotUnitRoles.GrantsTech("tech_center", none, true), Is.False, "on: a tech-named prerequisite nothing requires is not tech");
		}

		[Test]
		public void RequiredNamesAreTheRequirementsNotTheConditions()
		{
			var names = BotUnitRoles.RequiredPrerequisiteNames(new[] { "radar", "!tech_center", "~hidden", "" });
			Assert.That(names, Is.EquivalentTo(new[] { "radar", "hidden" }), "a '~' entry is hidden but still required; a '!' entry is a condition");
		}

		[Test]
		public void TheTechSwitchIsReadAndOffByDefault()
		{
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Contain("public readonly bool TechByRequirement = false;"));
			Assert.That(u, Does.Contain("public readonly int TechTopTiers = 2;"));
			Assert.That(u, Does.Contain("BuildRoleMap(rules, byRequirement, TechTopTiers)"));
			Assert.That(u, Does.Contain("Collect(a, rules, infantryArmors, vehicleArmors, FrozenSet<string>.Empty, false, false)"));
		}

		// TEMPLATE-ROLES-01 item 1: a 4-tier dummy faction. The tech center and the tier-2 radar grant a required prerequisite in the top two tiers;
		// the power plant and barracks (tier 1) are not tech. The tank is a unit: it sets a requirement, never a building tier.
		static Dictionary<string, string[]> DummyRequires() => new(StringComparer.Ordinal)
		{
			["conyard"] = Array.Empty<string>(),
			["power"] = new[] { "conyard" },
			["barracks"] = new[] { "conyard" },
			["radar"] = new[] { "power", "barracks" },
			["techcenter"] = new[] { "radar" },
			["tank"] = new[] { "techcenter" },
		};

		static Dictionary<string, string[]> DummyGrants() => new(StringComparer.Ordinal)
		{
			["conyard"] = new[] { "conyard" },
			["power"] = new[] { "power" },
			["barracks"] = new[] { "barracks" },
			["radar"] = new[] { "radar" },
			["techcenter"] = new[] { "techcenter" },
			["tank"] = Array.Empty<string>(),
		};

		static readonly string[] DummyBuildings = { "conyard", "power", "barracks", "radar", "techcenter" };

		[Test]
		public void DummyFourTierHeightsCountTheChainAboveEachBuilding()
		{
			var height = BotUnitRoles.PrereqHeights(DummyRequires(), DummyGrants(), DummyBuildings);
			Assert.That(height["techcenter"], Is.EqualTo(0));
			Assert.That(height["radar"], Is.EqualTo(1));
			Assert.That(height["power"], Is.EqualTo(2));
			Assert.That(height["barracks"], Is.EqualTo(2));
			Assert.That(height["conyard"], Is.EqualTo(3));
		}

		[Test]
		public void TechIsTheTopTwoTiersThatGrantARequiredPrerequisite()
		{
			var requires = DummyRequires();
			var grants = DummyGrants();
			var required = requires.Values.SelectMany(x => x).ToFrozenSet(StringComparer.Ordinal);
			var top = BotUnitRoles.TopTierBuildings(requires, grants, DummyBuildings, 2);
			var tech = DummyBuildings.Where(b => top[b] && grants[b].Any(g => BotUnitRoles.GrantsTech(g, required, true))).ToArray();
			Assert.That(tech, Is.EquivalentTo(new[] { "radar", "techcenter" }));
			Assert.That(top["power"], Is.False, "tier 1 is not a top tier");
			Assert.That(top["barracks"], Is.False, "tier 1 is not a top tier");
		}

		[Test]
		public void OneTopTierIsOnlyTheTechCenter()
		{
			var top = BotUnitRoles.TopTierBuildings(DummyRequires(), DummyGrants(), DummyBuildings, 1);
			Assert.That(DummyBuildings.Where(b => top[b]), Is.EquivalentTo(new[] { "techcenter" }));
		}

		// Two factions share powerplant (anypower): A is 3 deep, B is 5 deep. Each techcenter is tech; the shared power plant is not. A component pass would
		// judge A by B's depth and lose A's techcenter; local height does not.
		[Test]
		public void TwoFactionsSharingPowerAreEachJudgedByTheirOwnTree()
		{
			var requires = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["powerplant"] = Array.Empty<string>(),
				["a_barracks"] = new[] { "anypower" },
				["a_techcenter"] = new[] { "a_barracks" },
				["a_tank"] = new[] { "a_tc" },
				["b1"] = new[] { "anypower" },
				["b2"] = new[] { "b1" },
				["b3"] = new[] { "b2" },
				["b_techcenter"] = new[] { "b3" },
				["b_tank"] = new[] { "b_tc" },
			};
			var grants = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["powerplant"] = new[] { "anypower" },
				["a_barracks"] = new[] { "a_barracks" },
				["a_techcenter"] = new[] { "a_tc" },
				["a_tank"] = Array.Empty<string>(),
				["b1"] = new[] { "b1" },
				["b2"] = new[] { "b2" },
				["b3"] = new[] { "b3" },
				["b_techcenter"] = new[] { "b_tc" },
				["b_tank"] = Array.Empty<string>(),
			};
			var buildings = new[] { "powerplant", "a_barracks", "a_techcenter", "b1", "b2", "b3", "b_techcenter" };
			var required = requires.Values.SelectMany(x => x).ToFrozenSet(StringComparer.Ordinal);
			var top = BotUnitRoles.TopTierBuildings(requires, grants, buildings, 2);
			var tech = buildings.Where(b => top[b] && grants[b].Any(g => BotUnitRoles.GrantsTech(g, required, true))).ToArray();
			Assert.That(tech, Does.Contain("a_techcenter"), "A's techcenter is tech even though B is deeper");
			Assert.That(tech, Does.Contain("b_techcenter"));
			Assert.That(tech, Does.Not.Contain("powerplant"), "the shared power plant is not tech");
			Assert.That(tech, Does.Not.Contain("b1"), "B's first tier is not tech");
		}

		// TEMPLATE-ROLES-01 item 1 (Orchestrator 12-13): a leaf naval yard with Production is not tech; a leaf battlelab without Production is.
		[Test]
		public void ALeafNavalYardWithProductionIsNotTechAndALeafBattlelabWithoutItIs()
		{
			Assert.That(BotUnitRoles.TechTier(true, true, true), Is.False, "a leaf naval yard (Production) is not tech");
			Assert.That(BotUnitRoles.TechTier(true, true, false), Is.True, "a leaf battlelab without Production is tech");
			Assert.That(BotUnitRoles.TechTier(false, true, false), Is.False, "a top-tier building that grants nothing required is not tech");
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Contain("TechTier(grants, topTier, a.HasTraitInfo<ProductionInfo>())"));
		}

		// TEMPLATE-ROLES-01 arm-all: with the switch off, the name map is the map this trait always built. The 4-tier fixture's tech bit under the name test is
		// exactly the one building whose granted name carries "tech".
		[Test]
		public void WithTheSwitchOffTheNameMapTagsOnlyTheTechNamedBuilding()
		{
			var none = FrozenSet<string>.Empty;
			var grants = DummyGrants();
			var tagged = DummyBuildings.Where(b => BotUnitRoles.GrantsTech(grants[b][0], none, false)).ToArray();
			Assert.That(tagged, Is.EquivalentTo(new[] { "techcenter" }));
		}

		[Test]
		public void TheTechArmIsOnOneInstanceWithTheAblationAsItsOffPath()
		{
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Contain("ByRequirement = TechByRequirement ? MapSet(rules, info, true) : ByName;"));
			Assert.That(u, Does.Contain("ablateTechRequirement.Off(owner, AblationIds.TechByRequirement)"));
			Assert.That(u, Does.Contain("var statistics = BotUnitRoles.BuildRoleMap(rules, byRequirement, TechTopTiers);"));
		}

		// TEMPLATE-ROLES-01 F3 (Orchestrator 12-13): a prerequisite cycle (soviet nuclearreactor <-> battlelab) collapses to one component: both get one height,
		// finite. The superweapon requires the cycle, so the cycle sits one above it.
		[Test]
		public void APrerequisiteCycleCollapsesToOneHeight()
		{
			var requires = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["nuclearreactor"] = new[] { "battlelab_granted" },
				["battlelab"] = new[] { "reactor_granted" },
				["superweapon"] = new[] { "battlelab_granted" },
			};
			var grants = new Dictionary<string, string[]>(StringComparer.Ordinal)
			{
				["nuclearreactor"] = new[] { "reactor_granted" },
				["battlelab"] = new[] { "battlelab_granted" },
				["superweapon"] = Array.Empty<string>(),
			};
			var height = BotUnitRoles.PrereqHeights(requires, grants, new[] { "nuclearreactor", "battlelab", "superweapon" });
			Assert.That(height["nuclearreactor"], Is.EqualTo(height["battlelab"]), "the cycle is one component");
			Assert.That(height["battlelab"], Is.EqualTo(1), "the superweapon requires the cycle, so the cycle sits one above it");
			Assert.That(height["superweapon"], Is.EqualTo(0));
		}

		[Test]
		public void TheLogShowsTheMapTheOwnerReadsAndTheTechValueIsNotALearnable()
		{
			var u = Source("mods/Cameo/Traits/BotModules/BotUnitRoles.cs");
			Assert.That(u, Does.Contain("var active = TechOn ? Info.ByRequirement : Info.ByName;"));
			Assert.That(u, Does.Contain("Not a learnable yet (no learnables row); clamped 1..4."));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
	}
}
