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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class ZergCreepCrawl01Test
	{
		static MiniYaml Yaml(MiniYamlMirrorNode node) => new(node.Value,
			node.Children.Select(c => new MiniYamlNode(c.Key, Yaml(c))).ToArray());

		[TestCase("zerg_sunkencolony_defense", CreepLinkCA.Role.Ground)]
		[TestCase("zerg_sporecolony", CreepLinkCA.Role.Air)]
		[TestCase("zerg_creepcolony", CreepLinkCA.Role.Plain)]
		public void InheritedWeaponsFollowDefaultGrant(string name, CreepLinkCA.Role expected)
		{
			var root = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (root != null && !File.Exists(Path.Combine(root.FullName, "mods/cameo/mod.yaml")))
				root = root.Parent;
			var rules = MiniYamlMirrorRuleset.FromRepo(root.FullName);
			var profile = rules.Resolve(name);
			var traits = new List<TraitInfo>();
			foreach (var node in profile.ChildrenNamed("GrantCondition"))
			{
				var grant = (TraitInfo)Activator.CreateInstance(typeof(ArmamentInfo).Assembly.GetType("OpenRA.Mods.Common.Traits.GrantConditionInfo", true), true);
				FieldLoader.Load(grant, Yaml(node));
				traits.Add(grant);
			}

			foreach (var node in profile.ChildrenNamed("Armament"))
			{
				var arm = new ArmamentInfo();
				FieldLoader.Load(arm, Yaml(node));
				var fields = rules.ResolveWeapon(arm.Weapon).Children.Where(c => c.Key == "ValidTargets" || c.Key == "InvalidTargets")
					.Select(c => new MiniYamlNode(c.Key, Yaml(c))).ToArray();
				typeof(ArmamentInfo).GetProperty(nameof(arm.WeaponInfo)).SetValue(arm, new WeaponInfo(new MiniYaml(null, fields)));
				traits.Add(arm);
			}

			Assert.That(CreepLinkCA.Weapon(new ActorInfo(name, traits.ToArray())), Is.EqualTo(expected));
		}

		[Test]
		public void OnlyAnOrderedLinkMayMoveAndOnlyWithoutOtherTechIsCreepRequired()
		{
			Assert.That(CreepLinkCA.Ordered(true, true), Is.False);
			Assert.That(CreepLinkCA.Ordered(false, false), Is.False);
			Assert.That(CreepLinkCA.Ordered(true, false), Is.True);
			Assert.That(CreepLinkCA.ColonyOnly(true, true), Is.False);
			Assert.That(CreepLinkCA.ColonyOnly(true, false), Is.True);
		}

		[Test]
		public void LastMissingAirSlotThenGround()
		{
			bool Open(int standing, int queued) => AaFirstCA.First([new AaFirstCA.Defence("aa", true, true)], standing + queued, standing + queued, 2).Length != 0;
			Assert.That(CreepLinkCA.Preferred(CreepLinkCA.Role.Air, Open(1, 0), true), Is.True);
			Assert.That(CreepLinkCA.Preferred(CreepLinkCA.Role.Air, Open(1, 1), true), Is.False);
			Assert.That(CreepLinkCA.Preferred(CreepLinkCA.Role.Ground, Open(2, 0), true), Is.True);
		}

		static ActorInfo Fixture(string requires, params string[] gives)
		{
			var need = new RequiresBuildableAreaInfo();
			var grant = new GivesBuildableAreaInfo();
			typeof(RequiresBuildableAreaInfo).GetField(nameof(need.AreaTypes)).SetValue(need, new[] { requires }.ToFrozenSet());
			typeof(GivesBuildableAreaInfo).GetField(nameof(grant.AreaTypes)).SetValue(grant, gives.ToFrozenSet());
			return new ActorInfo("test", new BuildableInfo(), new BuildingInfo(), grant, need);
		}

		[Test]
		public void BothTwinsRequireTheRightGrant()
		{
			var colony = Fixture("creep", "building", "creep");
			var spire = Fixture("creep", "building", "spire");
			var rax = Fixture("building", "building");
			foreach (var info in new[] { colony, spire, rax })
			{
				Assert.That(ExpansionPlannerBotModule.IsCrawlLink(info), Is.True);
				Assert.That(ExpansionPlannerBotModule.IsCrawlLink(info, false, true), Is.EqualTo(info != spire));
				Assert.That(BaseBuilderQueueEvalCA.IsCrawlLinkType(info, false, true), Is.EqualTo(info != spire));
				Assert.That(RefineryLawCrawlRoll.LegalLink(true, info, true), Is.EqualTo(info != spire));
				Assert.That(CreepLinkCA.Colony(info), Is.EqualTo(info == colony));
			}

			Assert.That(ExpansionPlannerBotModule.IsCrawlLink(colony, true, true), Is.False);
		}

		[TestCase(false, false, CreepLinkCA.Role.Plain)]
		[TestCase(false, true, CreepLinkCA.Role.Ground)]
		[TestCase(true, true, CreepLinkCA.Role.Air)]
		[TestCase(true, false, CreepLinkCA.Role.Air)]
		public void DefaultWeaponNeed(bool air, bool ground, CreepLinkCA.Role wanted)
		{
			foreach (var role in System.Enum.GetValues<CreepLinkCA.Role>())
				Assert.That(CreepLinkCA.Preferred(role, air, ground), Is.EqualTo(role == wanted));
		}

		[Test]
		public void DefenceLaneAndCapExceptionEndWithTheWant()
		{
			var s = new BaseBuildSnapshot { DefenceQueue = true, QueueSplit = true, ColonyOffer = "c" };
			Assert.That(s.ColonyStage(BaseBuildStage.S2ExpansionRefinery), Is.True);
			Assert.That(s.ColonyStage(BaseBuildStage.S9ExtraDefence), Is.False);
			Assert.That(CreepLinkCA.Admits("c", "c", true), Is.True);
			Assert.That(CreepLinkCA.Admits("c", "other", true), Is.False);
			Assert.That(CreepLinkCA.Admits("c", "c", false), Is.False);
			Assert.That(CreepLinkCA.Admits(null, "c", true), Is.False);
			s.ColonyOffer = null;
			Assert.That(s.ColonyStage(BaseBuildStage.S2ExpansionRefinery), Is.False);
		}
	}
}
