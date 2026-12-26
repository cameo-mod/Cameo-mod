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

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// A <c>-Key</c> in one block of a definition: the bots' yaml reader must end where the engine's own merge ends.
	/// Twin of RemovalAcrossBlocksTest in tools/tests/test_miniyaml.py.
	/// </summary>
	[TestFixture]
	public sealed class MiniYamlMirrorRemoval01Test
	{
		const string Base = "^Base:\n\tTrait:\n\t\tField: 1\n\tOther:\n\t\tKeep: 1\n\t\tDrop: 1\n";
		const string Missile = "^Missile:\n\tRange: 5\n\tWarhead@1Dam: SpreadDamage\n\t\tDamage: 100\n" +
			"\tWarhead@Percentage: AreaDamagePercentage\n\t\tDamage: 5\n";

		static MiniYamlMirrorNode Mirror(params string[] blocks) =>
			MiniYamlMirrorRuleset.FromTexts([], blocks.Select((text, i) => ($"{i}.yaml", text))).ResolveWeapon("a");

		static MiniYaml Engine(params string[] blocks) =>
			MiniYaml.Merge(blocks.Select((text, i) => MiniYaml.FromString(text, $"{i}.yaml"))).Single(n => n.Key == "a").Value;

		static IEnumerable<string> Lines(MiniYamlMirrorNode node, string indent = "") =>
			node.Children.SelectMany(c => Lines(c, indent + "\t").Prepend($"{indent}{c.Key}: {c.Value}"));

		static IEnumerable<string> Lines(MiniYaml node, string indent = "") =>
			node.Nodes.SelectMany(n => Lines(n.Value, indent + "\t").Prepend($"{indent}{n.Key}: {n.Value.Value}"));

		static void AssertLikeEngine(params string[] blocks) =>
			Assert.That(Lines(Mirror(blocks)).ToArray(), Is.EqualTo(Lines(Engine(blocks)).ToArray()));

		[Test]
		public void LaterBlockRemovesAnInheritedNode() =>
			AssertLikeEngine(Base, "a:\n\tInherits: ^Base\n", "a:\n\t-Trait:\n");

		[Test]
		public void RemovalCoversANodeAnEarlierBlockChanged() =>
			AssertLikeEngine(Base, "a:\n\tInherits: ^Base\n\tTrait:\n\t\tField: 2\n", "a:\n\t-Trait:\n");

		[Test]
		public void NodeAddedAfterARemovalStartsEmpty() =>
			AssertLikeEngine(Base, "a:\n\tInherits: ^Base\n\tTrait:\n\t\tField: 2\n", "a:\n\t-Trait:\n", "a:\n\tTrait:\n\t\tNew: 3\n");

		[Test]
		public void LaterBlockChangesANodeAddedAfterARemoval() =>
			AssertLikeEngine(Base, "a:\n\tInherits: ^Base\n\t-Trait:\n\tTrait:\n\t\tNew: 3\n", "a:\n\tTrait:\n\t\tNew: 4\n");

		[Test]
		public void TheSameRulesHoldOneLevelDeeper()
		{
			AssertLikeEngine(Base, "a:\n\tInherits: ^Base\n\tOther:\n\t\tDrop: 2\n", "a:\n\tOther:\n\t\t-Drop:\n");
			AssertLikeEngine(Base, "a:\n\tInherits: ^Base\n", "a:\n\tOther:\n\t\t-Drop:\n", "a:\n\tOther:\n\t\tDrop: 3\n");
			AssertLikeEngine(Base, "a:\n\tFresh:\n\t\tX: 1\n\t\t-X:\n\t\tY: 2\n");
		}

		[Test]
		public void WithoutARemovalBlocksMergeAsBefore() =>
			AssertLikeEngine(Base, "a:\n\tInherits: ^Base\n\tTrait:\n\t\tField: 2\n", "a:\n\tTrait:\n\t\tNew: 3\n\tOther:\n\t\tKeep: 4\n");

		[Test]
		public void InheritedPercentageWarheadIsRemovedAndAPlainInheritKeepsIt()
		{
			string[] removal = [Missile, "a:\n\tInherits: ^Missile\n", "a:\n\t-Warhead@Percentage:\n\tWarhead@1Dam:\n\t\tDamage: 200\n"];
			AssertLikeEngine(removal);
			Assert.That(Mirror(removal).Child("Warhead@Percentage"), Is.Null);
			Assert.That(Mirror(removal).Get("Warhead@1Dam", "Damage"), Is.EqualTo("200"));

			string[] plain = [Missile, "a:\n\tInherits: ^Missile\n", "a:\n\tRange: 7\n"];
			AssertLikeEngine(plain);
			Assert.That(Mirror(plain).Get("Warhead@Percentage", "Damage"), Is.EqualTo("5"));
			Assert.That(Mirror(plain).Get("Range"), Is.EqualTo("7"));
		}

		[Test]
		public void NestedWarheadInheritanceAndInheritsAliasMatchEngine()
		{
			string[] blocks =
			[
				"^SharedWarhead:\n\tDamage: 120\n\tArmor: Heavy\n\tType: Kinetic\n",
				"^InheritedWarhead:\n\tInherits: ^SharedWarhead\n\t-Damage:\n\tDamage: 80\n\tArmor: Light\n",
				"^BaseWeapon:\n\tWarhead@1Dam:\n\t\tInherits@Template: ^InheritedWarhead\n\t\tDamage: 60\n\tWarhead@2Mask:\n\t\tInherits@Template: ^SharedWarhead\n\t\t-Armor:\n",
				"a:\n\tInherits: ^BaseWeapon\n\tWarhead@1Dam:\n\t\t-Type:\n\t\tType: Thermal\n\t\tArmor: Concrete\n"
			];

			AssertLikeEngine(blocks);
			var resolved = Mirror(blocks);
			Assert.That(resolved.Get("Warhead@1Dam", "Damage"), Is.EqualTo("60"));
			Assert.That(resolved.Get("Warhead@1Dam", "Armor"), Is.EqualTo("Concrete"));
			Assert.That(resolved.Get("Warhead@1Dam", "Type"), Is.EqualTo("Thermal"));
			Assert.That(resolved.Child("Warhead@1Dam").Child("Inherits@Template"), Is.Null);
			Assert.That(resolved.Child("Warhead@2Mask").Child("Armor"), Is.Null);
		}

		[Test]
		public void NestedCycleKeepsMirrorGuardAndDoesNotPoisonUnrelatedWeapons()
		{
			string[] cycle =
			[
				"^CycleA:\n\tInherits: ^CycleB\n\tFromA: 1\n",
				"^CycleB:\n\tInherits: ^CycleA\n\tFromB: 2\n",
				"a:\n\tWarhead@Cycle:\n\t\tInherits@Template: ^CycleA\n\t\tDamage: 3\n",
				"clean:\n\tWarhead@Direct:\n\t\tDamage: 9\n"
			];
			var rules = MiniYamlMirrorRuleset.FromTexts([], cycle.Select((text, i) => ($"{i}.yaml", text)));

			var first = rules.ResolveWeapon("a");
			Assert.That(first.Get("Warhead@Cycle", "FromA"), Is.EqualTo("1"));
			Assert.That(first.Get("Warhead@Cycle", "FromB"), Is.EqualTo("2"));
			Assert.That(first.Get("Warhead@Cycle", "Damage"), Is.EqualTo("3"));
			Assert.That(rules.CycleEvents, Is.GreaterThan(0));
			var firstCycleCount = rules.CycleEvents;

			rules.ResolveWeapon("a");
			Assert.That(rules.CycleEvents, Is.GreaterThan(firstCycleCount), "cycle-tainted resolutions must not be cached");
			var afterSecondCycle = rules.CycleEvents;
			Assert.That(rules.ResolveWeapon("clean").Get("Warhead@Direct", "Damage"), Is.EqualTo("9"));
			Assert.That(rules.CycleEvents, Is.EqualTo(afterSecondCycle), "an unrelated weapon should resolve cleanly after a cycle");
			Assert.Throws<OpenRA.YamlException>(() => Engine(cycle));
		}

		[Test]
		public void JoiningBlocksChangesNoInput()
		{
			var first = MiniYamlMirror.LoadText("a:\n\tTrait:\n\t\tField: 1\n");
			var second = MiniYamlMirror.LoadText("a:\n\tTrait:\n\t\tField: 2\n\t-Trait:\n");
			var merged = MiniYamlMirror.MergeDocuments(new[] { first, second })["a"];
			Assert.That(merged.Children.Select(c => c.Key).ToArray(), Is.EqualTo(new[] { "Trait", "-Trait" }));
			Assert.That(first[0].Get("Trait", "Field"), Is.EqualTo("1"));
			Assert.That(second[0].Get("Trait", "Field"), Is.EqualTo("2"));
		}
	}
}
