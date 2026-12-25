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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>CENSUS-DUMMY-FILTER-01 (design 03): the warhead-type table, the K1 rule, and the Python mirror parity.</summary>
	[TestFixture]
	public sealed class WeaponWarheadClassTest
	{
		// Expected excluded combat weapons from design 03 section 3. All are loaded from mods/cameo/weapons/weapons.yaml.
		static readonly string[] ExpectedExcluded =
		{
			"dummytargeting",
			"MADTankTargeting",
			"SupportDummyTargeting",
			"deploytargeting_5c0",
			"deploytargeting_10c0",
			"aadeploytargeting_8c0_AA",
		};

		static MiniYamlMirrorNode Warhead(string type, params MiniYamlMirrorNode[] fields) =>
			new MiniYamlMirrorNode("Warhead@1Dam", type, fields.ToList());

		static MiniYamlMirrorNode Field(string key, string value) => new MiniYamlMirrorNode(key, value, new List<MiniYamlMirrorNode>());

		static MiniYamlMirrorNode Weapon(params MiniYamlMirrorNode[] warheads) =>
			new MiniYamlMirrorNode("TestWeapon", null, warheads.ToList());

		// Resolved weapons, not raw nodes: value-less overrides such as "Warhead@Bullet_Light:" inherit their TYPE from a ^template.
		static IEnumerable<MiniYamlMirrorNode> ResolvedWeapons(MiniYamlMirrorRuleset rules)
		{
			foreach (var name in rules.Weapons.Keys)
			{
				if (name.StartsWith("^", StringComparison.Ordinal))
					continue;
				var resolved = rules.ResolveWeapon(name);
				if (resolved != null)
					yield return resolved;
			}
		}

		static string RepoRoot() => MiniYamlMirror.FindRepoRoot();

		static string ReadRepoFile(string relative) =>
			File.ReadAllText(Path.Combine(RepoRoot(), relative.Replace('/', Path.DirectorySeparatorChar))).Replace("\r\n", "\n");

		[Test]
		public void DamageWarheadWithPositiveDamageCounts()
		{
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("SpreadDamage", Field("Damage", "100")))), Is.True);
		}

		[Test]
		public void DamageWarheadWithoutDamageDoesNotCount()
		{
			// MADTankTargeting shape: TargetDamage with no Damage key is 0.
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("TargetDamage"))), Is.False);
		}

		[Test]
		public void DamageWarheadWithZeroDamageDoesNotCount()
		{
			// SupportDummyTargeting shape: TargetDamage with Damage 0.
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("TargetDamage", Field("Damage", "0")))), Is.False);
		}

		[Test]
		public void HealWithNegativeDamageDoesNotCount()
		{
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("SpreadDamage", Field("Damage", "-50")))), Is.False);
		}

		[Test]
		public void HealthPercentageDamageCountsOnItsPercentage()
		{
			// HealthPercentageDamageWarhead keeps its percentage in Damage (HealthPercentageDamageWarhead.cs:24).
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("HealthPercentageDamage", Field("Damage", "5")))), Is.True);
		}

		[Test]
		public void EffectWithDefaultRelationsCounts()
		{
			// Shrapnel with no ValidRelationships: the engine default includes Enemy (Warhead.cs:36).
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("FireShrapnel"))), Is.True);
		}

		[Test]
		public void EffectWithEnemyInRelationsCounts()
		{
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("GrantExternalCondition", Field("ValidRelationships", "Neutral, Enemy")))), Is.True);
		}

		[Test]
		public void AllyOnlyEffectDoesNotCount()
		{
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("GrantExternalCondition", Field("ValidRelationships", "Ally")))), Is.False);
		}

		[Test]
		public void VisualAndDummyWarheadsNeverCount()
		{
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("CreateEffect"), Warhead("LeaveSmudge"), Warhead("Dummy"))), Is.False);
		}

		[Test]
		public void UnknownTypeNeverCounts()
		{
			Assert.That(BotWarheadClass.TryFamily("NotAWarheadType", out _), Is.False);
			Assert.That(BotWarheadClass.WeaponCounts(Weapon(Warhead("NotAWarheadType", Field("Damage", "100")))), Is.False);
		}

		[Test]
		public void WeaponWithNoWarheadDoesNotCount()
		{
			Assert.That(BotWarheadClass.WeaponCounts(Weapon()), Is.False);
		}

		[Test]
		public void EveryLoadedWarheadTypeIsClassified()
		{
			var rules = MiniYamlMirrorRuleset.FromRepo(RepoRoot());
			var unknown = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var weapon in ResolvedWeapons(rules))
				foreach (var child in weapon.Children)
				{
					if (child.Key != "Warhead" && !child.Key.StartsWith("Warhead@", StringComparison.Ordinal))
						continue;
					if (!BotWarheadClass.TryFamily(child.Value, out _))
						unknown.Add(child.Value ?? "<null>");
				}

			Assert.That(unknown, Is.Empty, "Warhead TYPE(s) in the loaded rules that BotWarheadClass does not classify: " + string.Join(", ", unknown));
		}

		[Test]
		public void ExpectedDummyWeaponsAreExcludedFromTheCombatMedian()
		{
			var rules = MiniYamlMirrorRuleset.FromRepo(RepoRoot());
			foreach (var name in ExpectedExcluded)
			{
				var node = rules.ResolveWeapon(name);
				Assert.That(node, Is.Not.Null, name + " is not a loaded weapon");
				Assert.That(BotWarheadClass.WeaponCounts(node), Is.False, name + " should not count toward the combat median");
			}
		}

		[Test]
		public void SomeLoadedCombatWeaponCounts()
		{
			var rules = MiniYamlMirrorRuleset.FromRepo(RepoRoot());
			Assert.That(ResolvedWeapons(rules).Any(BotWarheadClass.WeaponCounts), Is.True);
		}

		[Test]
		public void CSharpTableEqualsPythonMirror()
		{
			var csharp = Regex.Matches(
					ReadRepoFile("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BotWarheadClass.cs"),
					@"\{ ""(\w+)"", BotWarheadFamily\.(\w+) \}")
				.Select(m => (Type: m.Groups[1].Value, Family: m.Groups[2].Value))
				.ToList();

			var python = ReadRepoFile("tools/balance/weapon_efficiency.py");
			var block = Regex.Match(python, @"WARHEAD_FAMILY = \{\n(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value;
			var pythonPairs = Regex.Matches(block, @"""(\w+)"": ""(\w+)""")
				.Select(m => (Type: m.Groups[1].Value, Family: m.Groups[2].Value))
				.ToList();

			Assert.That(csharp.Count, Is.EqualTo(49), "The C# table should list the 49 warhead types used by the loaded rules.");
			Assert.That(csharp.Select(p => p.Type).Distinct().Count(), Is.EqualTo(csharp.Count), "Duplicate type in the C# table.");
			Assert.That(pythonPairs.Select(p => p.Type).Distinct().Count(), Is.EqualTo(pythonPairs.Count), "Duplicate type in the Python mirror.");

			var csharpDict = csharp.ToDictionary(p => p.Type, p => p.Family, StringComparer.Ordinal);
			var pythonDict = pythonPairs.ToDictionary(p => p.Type, p => p.Family, StringComparer.Ordinal);
			Assert.That(csharpDict, Is.EquivalentTo(pythonDict));
		}
	}
}
