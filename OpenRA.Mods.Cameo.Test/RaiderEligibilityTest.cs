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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// RAIDER-ELIG-01 (rank 389, switch row raider_ceiling): the guerrilla raider is derived, not written. A raider is a mobile
	// ground unit with a declared guerrilla role or a statistical Skirmisher role; never a building, never an aircraft, never a ship. The cost ceiling is a
	// learned share of the median buildable mobile ground unit cost. Source pins (no ruleset load) plus the role outcome the
	// derivation gives to flyers: Gunship, Fighter or Bomber, never Skirmisher and never Scout.
	[TestFixture]
	public sealed class RaiderEligibilityTest
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";
		const string RaiderPart = Bots + "SquadManagerBotModuleCA.RaiderEligibility.cs";
		const string InfoPart = Bots + "SquadManagerBotModuleCAInfo.RaiderEligibility.cs";
		const string RaidPart = Bots + "SquadManagerBotModuleCA.RaidPackage.cs";
		const string SquadMain = Bots + "SquadManagerBotModuleCA.cs";
		const string PressurePart = Bots + "SquadManagerBotModuleCA.PressureLog.cs";
		const string AblationPart = Bots + "BotModuleLogic/AblationIds.RaiderCeiling.cs";
		const string Yaml = "mods/cameo/ai/ai.yaml";
		const string Learnables = "tools/ai/learnables.yaml";
		const string Switches = "tools/ai/increment_switches.yaml";

		// The retired identifier is assembled at run time, so this file never contains it.
		static readonly string Retired = "Guerrilla" + "Types";

		// The fixed cuts the classifier is driven with (hp 60th, speed 75th, cost 50th percentile).
		const int HpCut = 500;
		const int SpeedCut = 80;
		const int CostCut = 700;

		static string RepoRoot()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return dir.FullName;
		}

		static string RepoFile(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		static HashSet<string> Classify(BotUnitRoles.RoleFacts f) => BotUnitRoles.ClassifyRoles(f, HpCut, SpeedCut, CostCut);

		// A fast, valued flyer with a weapon. The aircraft branch of the classifier returns before any ground role is considered.
		static BotUnitRoles.RoleFacts Flyer(bool vtol, bool hitsAir, bool hitsGround) =>
			new() { Aircraft = true, Attacks = true, VTOL = vtol, CanHitAir = hitsAir, CanHitGround = hitsGround, Health = 900, Speed = 200, Cost = 1500 };

		[Test]
		public void TheEligibilityIsTheDerivedSkirmisherRoleOnMobileGround()
		{
			var src = RepoFile(RaiderPart);

			Assert.That(src, Does.Contain("internal bool IsGuerrillaRaider(ActorInfo ai)"));
			Assert.That(src, Does.Contain("set.Contains(BotUnitRole.Skirmisher)"), "a raider holds the derived Skirmisher role");
			Assert.That(src, Does.Contain("ai.HasTraitInfo<BuildingInfo>()"), "a building is never a raider");
			Assert.That(src, Does.Contain("ai.HasTraitInfo<AircraftInfo>()"), "an aircraft is never a raider");
			Assert.That(src, Does.Contain("ai.TraitInfoOrDefault<MobileInfo>()?.Locomotor == \"naval\""), "a ship is its own squad");
		}

		[Test]
		public void EveryCallSiteUsesTheDerivedRaiderNotAList()
		{
			var squad = RepoFile(SquadMain);
			var raid = RepoFile(RaidPart);
			var pressure = RepoFile(PressurePart);

			Assert.That(squad, Does.Contain("IsRaiderPick(u.Actor.Info) && Info.JoinGuerrilla > 0"), "a released defender joins by the derived raider");
			Assert.That(squad, Does.Contain("else if (IsRaiderPick(a.Info) && guerrillaRoll && HarassCapAllows(a, bot) && OpenGuerrillaSquad(bot) is { } guerrillaForce)"));
			Assert.That(squad, Does.Not.Contain("GuerrillaOutranksAir(Info.AirDoctrineEnabled"), "the air guerrilla branch is gone; air raiding stays with the air doctrine (Fable F4)");
			Assert.That(squad, Does.Contain("IsGuerrillaRaider(a.Info))"), "the roll-miss log reads the derived raider");
			Assert.That(raid, Does.Contain("IsGuerrillaRaider(ai) && CostWithin(ai, ceiling),"), "the raider pick reads the derived raider under the ceiling");
			Assert.That(pressure, Does.Contain("if (IsGuerrillaRaider(candidate.Item))"));
			Assert.That(pressure, Does.Contain("Int(\"raider_ceiling\", ceiling == int.MaxValue ? -1 : ceiling)"), "the probe logs the ceiling, -1 for none");
		}

		[Test]
		public void TheCeilingReadsTheLearnedKeyAndTheInfoPriorAndIsOffByDefault()
		{
			var src = RepoFile(RaiderPart);
			var info = RepoFile(InfoPart);

			Assert.That(src, Does.Contain("const string RaiderCeilingKnob = \"raid.guerrilla_cost_ceiling_permille\";"), "the learned key");
			Assert.That(src, Does.Contain("RefineryLearn.Resolve(raiderCeilingKnobs, RaiderCeilingKnob, Info.RaiderCostCeilingPermille, 1000, 10000)"), "resolved through the learned provider, clamped to the row bounds");
			Assert.That(src, Does.Contain("var median = costs[(costs.Count - 1) / 2];"), "the median of the buildable mobile ground pool");
			Assert.That(src, Does.Contain("internal bool RaiderCeilingOn => Info.RaiderCeilingOn && !ablateRaiderCeiling.Off(Player, AblationIds.RaiderCeiling);"));
			Assert.That(info, Does.Contain("public readonly int RaiderCostCeilingPermille = 3000;"), "the design prior");
			Assert.That(info, Does.Contain("public readonly bool RaiderCeilingOn = false;"), "the switch row is off until armed");
		}

		[Test]
		public void TheLearnedRowIsRank389AndWiredToTheSwitch()
		{
			var rows = RepoFile(Learnables);

			Assert.That(rows, Does.Contain("    raid.guerrilla_cost_ceiling_permille:\n        rank: 389\n"));
			Assert.That(Count(rows, "        rank: 389\n"), Is.EqualTo(1), "rank 389 is used once");
			Assert.That(rows, Does.Contain("        knob: RaiderCostCeilingPermille\n"));
			Assert.That(rows, Does.Contain("        bounds: min=1000,max=10000,safety_floor=1000,unit=permille\n"));
			Assert.That(rows, Does.Contain("        prior: 3000\n"));
			Assert.That(rows, Does.Contain("        switch: unscheduled\n"));
		}

		[Test]
		public void TheSwitchRowAndTheAblationIdShareOneName()
		{
			var switches = RepoFile(Switches);

			Assert.That(RepoFile(AblationPart), Does.Contain("public const string RaiderCeiling = \"raider_ceiling\";"));
			Assert.That(switches, Does.Contain("\n  raider_ceiling: restraint"), "the effect class");
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      RaiderCeilingOn: true\n  tac_air_edge:"), "the spec row sits right before the next row (12-19 integration: tac_air_edge follows it in the union order)");
		}

		[Test]
		public void OnlyGenericSquadsUseLoadTimeGuerrillaRoles()
		{
			var ai = RepoFile(Yaml);

			Assert.That(Count(ai, "\t\tRaiderCeilingOn: true #"), Is.EqualTo(6), "the six generic personality blocks arm the row");
			Assert.That(Count(ai, "\t\tAirScoutOn: true #"), Is.EqualTo(6), "beside the air_scout arms");
			Assert.That(Count(ai, "\t\tDerivedRaiders: true #"), Is.EqualTo(6), "the six generic personalities take the derived raiders");
			Assert.That(Count(ai, "\t\t" + Retired + ": "), Is.EqualTo(1));
			Assert.That(ai, Does.Not.Contain("SquadManagerBotModuleCA@classic." + Retired));
			Assert.That(Count(ai, "\t\tGuerrillaRolesOn: true #"), Is.EqualTo(6));
			Assert.That(RepoFile(RaiderPart), Does.Contain("if (!Info.DerivedRaiders)\n\t\t\t\treturn ai != null && Info." + Retired + ".Contains(ai.Name);"));
			Assert.That(RepoFile(InfoPart), Does.Contain("public readonly bool GuerrillaRolesOn = false;"));
			Assert.That(RepoFile(AblationPart), Does.Contain("public const string GuerrillaRoles = \"guerrilla_roles\";"));
			Assert.That(RepoFile(RaiderPart), Does.Contain("!ablateGuerrillaRoles.Off(Player, AblationIds.GuerrillaRoles)"));
			Assert.That(RepoFile(Switches), Does.Contain("\n  guerrilla_roles: capability"));
			Assert.That(RepoFile(Switches), Does.Contain("\n    SquadManagerBotModuleCA:\n      GuerrillaRolesOn: true\n"));
		}

		[Test]
		public void OnlyTheInfoFieldAndEligibilityReadTheLoadTimeSet()
		{
			var root = RepoRoot();
			var hits = new List<string>();
			foreach (var dir in new[] { "OpenRA.Mods.CA", "OpenRA.Mods.Cameo", "OpenRA.Mods.Cameo.Test" })
			{
				foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
				{
					var normalised = file.Replace('\\', '/');
					if (normalised.Contains("/bin/") || normalised.Contains("/obj/"))
						continue;

					if (File.ReadAllText(file).Contains(Retired, StringComparison.Ordinal))
						hits.Add(normalised);
				}
			}

			Assert.That(hits.Count, Is.EqualTo(2), "only the field and the eligibility branch reference the role set");
			Assert.That(hits.Exists(h => h.EndsWith("/SquadManagerBotModuleCA.cs")), Is.True);
			Assert.That(hits.Exists(h => h.EndsWith("/SquadManagerBotModuleCA.RaiderEligibility.cs")), Is.True);
		}

		[Test]
		public void TheCeilingNeverExcludesTheCheapestEligibleRaider()
		{
			Assert.That(SquadManagerBotModuleCA.CeilingWithExit(1000, 1500), Is.EqualTo(1500), "every raider costs above the median share: the cheapest stays eligible");
			Assert.That(SquadManagerBotModuleCA.CeilingWithExit(3000, 500), Is.EqualTo(3000), "a cheap raider leaves the median share in force");
			Assert.That(SquadManagerBotModuleCA.CeilingWithExit(3000, int.MaxValue), Is.EqualTo(3000), "no eligible raider: the ceiling stands");
		}

		// Role outcome for flyers. The derivation gives an aircraft its air role, never Skirmisher (so never a raider) and never Scout.
		// Expected categories: Gunship, Fighter or Bomber.
		[Test]
		public void FlyersAreGunshipFighterOrBomberNeverRaiderOrScout()
		{
			Assert.That(Classify(Flyer(vtol: true, hitsAir: false, hitsGround: true)), Is.EquivalentTo(new[] { BotUnitRole.Gunship }));
			Assert.That(Classify(Flyer(vtol: false, hitsAir: true, hitsGround: false)), Is.EquivalentTo(new[] { BotUnitRole.Fighter }));
			Assert.That(Classify(Flyer(vtol: false, hitsAir: false, hitsGround: true)), Is.EquivalentTo(new[] { BotUnitRole.Bomber }));
		}

		// Assumes the aircraft trait replaces MobileInfo (the OpenRA convention); not re-verified across every Cameo aircraft.
		[Test]
		public void AFastRevealingFlyerWithoutAMobileTraitGetsNoScoutRole()
		{
			var spotter = new BotUnitRoles.RoleFacts { Aircraft = true, Reveals = true, Speed = 300, Cost = 100 };

			Assert.That(Classify(spotter), Is.Empty);
		}

		[Test]
		public void AFastFragileGroundAttackerIsTheSkirmisherRaiderRole()
		{
			var buggy = new BotUnitRoles.RoleFacts { Mobile = true, Attacks = true, Health = 100, Speed = 110, Cost = 400, MaxRange = 5 * 1024 };

			Assert.That(Classify(buggy), Does.Contain(BotUnitRole.Skirmisher));
		}

		[Test]
		public void ADurableGroundUnitIsFrontlineNotTheRaiderRole()
		{
			var tank = new BotUnitRoles.RoleFacts { Mobile = true, Attacks = true, Health = 800, Speed = 60, Cost = 900, MaxRange = 5 * 1024 };

			Assert.That(Classify(tank), Does.Not.Contain(BotUnitRole.Skirmisher));
		}
	}
}
