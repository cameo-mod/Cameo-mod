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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ARTILLERY-DEMAND-01.
	[TestFixture]
	public sealed class ArtilleryDemand01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static int Count(string text, string part) => text.Split(new[] { part }, StringSplitOptions.None).Length - 1;

		[TestCase(0, 0, 100, 1.0, 100)] // nothing seen
		[TestCase(0, 3000, 200, 2.0, 100)]
		[TestCase(4000, 4000, 100, 1.0, 100)] // demand met
		[TestCase(4000, 9000, 100, 1.0, 100)]
		[TestCase(4000, 0, 0, 1.0, 100)] // gain off
		[TestCase(4000, 0, 100, 1.0, 200)]
		[TestCase(4000, 3000, 100, 1.0, 125)]
		[TestCase(4000, 0, 100, 0.5, 150)]
		[TestCase(4000, 0, 200, 2.0, 300)] // at most MaxGainPct above 100
		[TestCase(4000, 0, 100, 0.0, 100)] // never below 100
		public void TheTermOnlyAddsWeight(long target, long owned, int gain, double matchup, int term)
		{
			Assert.That(ArtilleryDemandCA.Term(target, owned, gain, matchup), Is.EqualTo(term));
		}

		[TestCase(0, 1000, 8000, 0)]
		[TestCase(3000, 1000, 8000, 3000)]
		[TestCase(10000, 1000, 8000, 4000)] // at most half of the non-artillery army
		[TestCase(3000, 2000, 20000, 6000)]
		[TestCase(3000, 250, 20000, 750)]
		[TestCase(3000, 1000, 0, 0)]
		public void TheTargetIsCappedByTheEscort(long siege, int permille, long escort, long target)
		{
			Assert.That(ArtilleryDemandCA.Target(siege, permille, escort), Is.EqualTo(target));
		}

		[Test]
		public void ReachIsWeightedByValueAndSiegeByTheMainTarget()
		{
			Assert.That(ArtilleryDemandCA.Reach(0, 0), Is.EqualTo(0));
			Assert.That(ArtilleryDemandCA.Reach((5120L * 100) + (8192L * 300), 400), Is.EqualTo(7424));
			Assert.That(ArtilleryDemandCA.Siege(0, 0, 0), Is.EqualTo(0));
			Assert.That(ArtilleryDemandCA.Siege(1000, 0, 0), Is.EqualTo(1000));
			Assert.That(ArtilleryDemandCA.Siege(1000, 3000, 2), Is.EqualTo(2500));
		}

		static BitSet<TargetableType> Types(params string[] types) => new(types);

		// One weapon with one damaging warhead that carries the weapon's own target mask.
		static ArtilleryWeaponCA Gun(int range, int damage, params string[] types) =>
			new(range, Types(types), default, false, (damage, Types(types), default));

		[TestCase("Air")]
		[TestCase("Helicopter")]
		[TestCase("Aircraft")]
		[TestCase("Air,Helicopter,Aircraft")]
		public void AntiAirWeaponsHaveNoGroundRange(string types)
		{
			var weapons = new[] { Gun(9000, 50, types.Split(',')) };
			Assert.That(ArtilleryDemandCA.GroundRange(weapons, ArtilleryDemandCA.StructureTargets), Is.EqualTo(0));
			Assert.That(ArtilleryDemandCA.GroundRange(weapons, ArtilleryDemandCA.ArmyTargets), Is.EqualTo(0));
		}

		[Test]
		public void OnlyTheWeaponsThatHitTheGroundCount()
		{
			var mixed = new[] { Gun(7000, 50, "Ground", "Air") };
			Assert.That(ArtilleryDemandCA.GroundRange(mixed, ArtilleryDemandCA.StructureTargets), Is.EqualTo(7000));

			var both = new[] { Gun(9000, 50, "Air", "Helicopter"), Gun(5000, 50, "Ground", "Water") };
			Assert.That(ArtilleryDemandCA.GroundRange(both, ArtilleryDemandCA.StructureTargets), Is.EqualTo(5000));

			var airDamageOnly = new[] { new ArtilleryWeaponCA(9000, Types("Ground", "Air"), default, false, (50, Types("Air"), default)) };
			Assert.That(ArtilleryDemandCA.GroundRange(airDamageOnly, ArtilleryDemandCA.StructureTargets), Is.EqualTo(0));

			var healing = new[] { Gun(9000, -50, "Ground") };
			Assert.That(ArtilleryDemandCA.GroundRange(healing, ArtilleryDemandCA.ArmyTargets), Is.EqualTo(0));

			// The same zero-damage warhead twice: with a launched payload it is artillery, as a targeting marker it is nothing.
			var launcher = new[] { new ArtilleryWeaponCA(15000, Types("Ground", "Water"), default, true, (0, Types("Ground", "Water"), default)) };
			Assert.That(ArtilleryDemandCA.GroundRange(launcher, ArtilleryDemandCA.StructureTargets), Is.EqualTo(15000), "the damage is on the launched missile");

			var marker = new[]
			{
				new ArtilleryWeaponCA(10240, Types("Infantry", "Vehicle", "Structure", "Defense"), default, false,
					(0, Types("Ground", "Water"), default))
			};
			Assert.That(ArtilleryDemandCA.GroundRange(marker, ArtilleryDemandCA.StructureTargets), Is.EqualTo(0), "SupportDummyTargeting");
			Assert.That(ArtilleryDemandCA.GroundRange(marker, ArtilleryDemandCA.ArmyTargets), Is.EqualTo(0));

			var antiInfantry = new[] { new ArtilleryWeaponCA(6000, Types("Ground"), Types("Structure", "Vehicle"), false, (50, Types("Ground"), default)) };
			Assert.That(ArtilleryDemandCA.GroundRange(antiInfantry, ArtilleryDemandCA.StructureTargets), Is.EqualTo(0));
			Assert.That(ArtilleryDemandCA.GroundRange(antiInfantry, ArtilleryDemandCA.ArmyTargets), Is.EqualTo(6000));
		}

		[TestCase("FireShrapnelWarhead", true)]
		[TestCase("BackFireShrapnelWarhead", true)]
		[TestCase("FireClusterWarhead", true)]
		[TestCase("FireFragmentWarhead", true)]
		[TestCase("AttachDelayedWeaponWarhead", true)]
		[TestCase("TargetDamageWarhead", false)]
		[TestCase("SpawnActorWarhead", false)]
		[TestCase("CreateEffectWarhead", false)]
		public void OnlyWarheadsThatFireAnotherWeaponDeliver(string warhead, bool delivers)
		{
			Assert.That(ArtilleryDemandCA.FiresAnotherWeapon(warhead), Is.EqualTo(delivers));
		}

		[Test]
		public void TheRowIsOffInCodeAndMultipliesTheCounterTerm()
		{
			Assert.That(AblationIds.ArtilleryDemand01, Is.EqualTo("artillery_demand_01"));
			Assert.That(RepoFile(Bots + "UnitBuilderBotModuleCA.cs"), Does.Contain("public readonly bool ArtilleryDemand01 = false;")
				.And.Contain("counterPcts[i] = UnitRoll.MulPct(counterPcts[i], ArtilleryDemandPct(pool[i], roles));")
				.And.Contain("\n\t\t\tArtilleryDemandRefresh();\n"));

			var wiring = RepoFile(Bots + "UnitBuilderBotModuleCA.ArtilleryDemand01.cs");
			Assert.That(wiring, Does.Contain("!ablateArtilleryDemand.Off(player, AblationIds.ArtilleryDemand01)"));
			Assert.That(wiring, Does.Contain("if (artilleryTerm <= 100 || !ArtilleryDemandOn)\n\t\t\t\treturn 100;"), "no demand: the roll is unchanged");
			Assert.That(wiring, Does.Contain("provider.RememberedDefences()"), "seen defences only");
			Assert.That(wiring, Does.Contain("info.TraitInfos<BaseSpawnerMasterInfo>().Where(s => s is not MobSpawnerMasterInfo)"), "launched payloads deliver");
			Assert.That(wiring, Does.Contain("ArtilleryDemandCA.FiresAnotherWeapon(w.GetType().Name)"));
			Assert.That(wiring, Does.Contain("&& !ablateArtilleryDemand.Off(player, AblationIds.ArtilleryDemand01) && CensusOn;"), "no census, no row: never a world walk");
			Assert.That(wiring, Does.Contain("foreach (var queue in AIUtils.FindEnabledQueues(player))"), "the shared queue index");
			Assert.That(wiring, Does.Not.Contain("world.Actors").And.Not.Contain("ActorsWithTrait").And.Not.Contain("FindQueuesByCategory"));
			Assert.That(wiring, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\treadonly SortedSet<string> artilleryQualified"), "diagnostic state is DEV only");
			Assert.That(Count(wiring, "artilleryQualified.Add("), Is.EqualTo(1));
			Assert.That(RepoFile("tools/ai/increment_switches.yaml"), Does.Contain("\n  artillery_demand_01: [ub_visit_census]"));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Count(yaml, "\t\tArtilleryDemand01: true\n"), Is.EqualTo(1), "armed once, in the generic unit builder block");
		}

		[Test]
		public void BothValuesAreRegisteredAndFrozen()
		{
			var registry = RepoFile("tools/ai/learnables.yaml");
			foreach (var key in new[] { ArtilleryDemandCA.ValueKnob, ArtilleryDemandCA.GainKnob })
			{
				var start = registry.IndexOf("\n    " + key + ":\n", StringComparison.Ordinal);
				Assert.That(start, Is.GreaterThan(0), key);
				var end = registry.IndexOf("activation_note:", start, StringComparison.Ordinal);
				Assert.That(registry.Substring(start, end - start), Does.Contain("\n        state: frozen_until_training_gate\n"), key);
			}
		}
	}
}
