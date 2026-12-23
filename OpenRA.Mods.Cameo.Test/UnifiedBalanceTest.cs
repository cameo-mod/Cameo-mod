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
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class UnifiedBalanceTest
	{
		// W, the target's one or two types T, C, the layer percentage, armor, damage, over time, damage dealt.
		[TestCase(25, 25, 25, 25, 25, 30, 4000, false, 469)]
		[TestCase(59, 195, 73, 100, 89, 40, 8000, false, 4685)]
		[TestCase(100, 100, 100, 100, 100, 100, 4000, false, 1000)]
		[TestCase(169, 80, 400, 50, 115, 75, 9, false, 1)]
		[TestCase(99, 99, 99, 269, 138, 75, 100, false, 13)]
		[TestCase(165, 101, 50, 333, 157, 75, 3600, false, 2479)]
		[TestCase(71, 250, 250, 71, 108, 10, 250000, false, 245354)]
		[TestCase(100, 99, 99, 280, 140, 0, 37171, true, 52039)]
		[TestCase(333, 71, 101, 101, 142, 75, 999, true, 810)]
		[TestCase(169, 36, 36, 59, 71, 20, 4000, true, 2366)]
		[TestCase(125, 280, 280, 36, 108, 100, 3600, true, 1944)]
		public void LayersAndArmor(int w, int t1, int t2, int c, int percent, int armor, int damage, bool overTime, int dealt)
		{
			var v = UnifiedBalance.Percent(w, t1, t2, c);
			Assert.That(v, Is.EqualTo(percent * 100));
			Assert.That(UnifiedBalance.Layered((Int128)damage * 1000000, v, armor, overTime, 10 * armor, out _), Is.EqualTo(dealt));
		}

		[Test]
		public void TheFixedPartIsTakenOncePerImpact()
		{
			// 89% of 8000 is 7120; divided by 1.4 that is 5085, and the impact loses 400 once.
			var first = UnifiedBalance.Layered((Int128)8000 * 1000000, 8900, 40, false, 400, out var left);
			var second = UnifiedBalance.Layered((Int128)8000 * 1000000, 8900, 40, false, left, out _);
			Assert.That(first, Is.EqualTo(4685));
			Assert.That(second, Is.EqualTo(5085));
		}

		[Test]
		public void WithoutTheWorldTraitNothingChanges()
		{
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "TraitDict", Activator.CreateInstance(typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true), true));
			var worldActor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			Set(worldActor, "World", world);
			Set(world, "WorldActor", worldActor);

			var args = new WarheadArgs { SourceActor = worldActor };
			Assert.That(UnifiedBalance.IsOn(worldActor), Is.False);
			Assert.That(UnifiedBalance.Versus(worldActor, new Dictionary<string, int> { { "Heavy", 50 } }, args, out _), Is.False);
			Assert.That(UnifiedBalance.Final(worldActor, worldActor, args, 10000, this), Is.EqualTo(10000));
		}

		// A shooter of the Tank class and a target of 40 armor, every layer at 100: 8,000 damage is 8000 / 1.4 = 5714,
		// less 400 once per impact.
		const string Rows = "U\tshooter\tMedium\tVehicle\tTank\t30\tTank\t1000000\nU\ttarget\tHeavy\tVehicle\tTank\t40\tTank\t1000000\n"
			+ "W\tgun\tTank\t1000000\tExplosive\tCannon\tTank\nT\t0\tExplosive\tHeavy\t100\nT\t1\tCannon\tVehicle\t100\nT\t2\tTank\tTank\t100\nP\tReactive\n";

		[Test]
		public void AShooterThatIsGoneStillHits()
		{
			var scene = new Scene(true);
			var shooter = scene.Actor("shooter");
			var victim = scene.Actor("target");

			// Its first shot lands after its death: nothing may be asked of it but its type and its number.
			Set(shooter, "Disposed", true);
			Assert.That(scene.Hit(victim, shooter, 1, 8000), Is.EqualTo(5314));

			var living = scene.Actor("shooter");
			Assert.That(scene.Hit(victim, living, 2, 8000), Is.EqualTo(5314));
			Set(living, "Disposed", true);
			Assert.That(scene.Hit(victim, living, 3, 8000), Is.EqualTo(5314));
		}

		[Test]
		public void TheSecondWarheadOfAnImpactFindsAVictimThatIsGone()
		{
			var scene = new Scene(true);
			var shooter = scene.Actor("shooter");
			var victim = scene.Actor("target");
			Assert.That(scene.Hit(victim, shooter, 1, 8000), Is.EqualTo(5314));

			// The first warhead killed it. The second one of the same impact pays no fixed part, and the game goes on.
			Set(victim, "Disposed", true);
			Assert.That(scene.Hit(victim, shooter, 1, 8000, "second"), Is.EqualTo(5714));
		}

		[Test]
		public void TwoShotsOnOneSpotInOneTickBothPayTheFixedPart()
		{
			var scene = new Scene(true);
			var shooter = scene.Actor("shooter");
			var victim = scene.Actor("target");

			// Two barrels, each with a weapon of two warheads: the first warhead of each shot loses 400, the second nothing.
			for (var shot = 0; shot < 3; shot++)
			{
				Assert.That(scene.Hit(victim, shooter, 1, 8000), Is.EqualTo(5314));
				Assert.That(scene.Hit(victim, shooter, 1, 8000, "second"), Is.EqualTo(5714));
			}
		}

		[Test]
		public void AWarheadThatHitsTwicePerImpactPaysOnce()
		{
			var scene = new Scene(true);
			var shooter = scene.Actor("shooter");
			var victim = scene.Actor("target");
			for (var shot = 0; shot < 2; shot++)
			{
				Assert.That(scene.Hit(victim, shooter, 1, 8000), Is.EqualTo(5314));
				Assert.That(scene.Hit(victim, shooter, 1, 8000, "first", true), Is.EqualTo(5714));
			}
		}

		[Test]
		public void TwoWorldsInTurn()
		{
			var on = new Scene(true);
			var off = new Scene(false);
			var shooter = on.Actor("shooter");
			var victim = on.Actor("target");
			var otherShooter = off.Actor("shooter");
			var otherVictim = off.Actor("target");

			Assert.That(on.Hit(victim, shooter, 1, 8000), Is.EqualTo(5314));
			Assert.That(off.Hit(otherVictim, otherShooter, 1, 8000), Is.EqualTo(8000));
			Assert.That(UnifiedBalance.IsOn(otherVictim), Is.False);
			Assert.That(on.Hit(victim, shooter, 2, 8000), Is.EqualTo(5314));
		}

		[Test]
		public void AnArmorSwitchedOnLaterCounts()
		{
			var scene = new Scene(true);
			var shooter = scene.Actor("shooter");
			var victim = scene.Actor("target");
			var shield = scene.Armor(victim, "Shield", false);
			var plating = scene.Armor(victim, "Reactive", false);
			var rows = new Dictionary<string, int> { { "Shield", 40 }, { "Reactive", 50 }, { "Heavy", 10 } };
			var args = scene.Args(shooter, 1);

			Assert.That(UnifiedBalance.Versus(victim, rows, args, out var versus), Is.True);
			Assert.That(versus, Is.EqualTo(100));
			Set(shield, "IsTraitDisabled", false);
			UnifiedBalance.Versus(victim, rows, args, out versus);
			Assert.That(versus, Is.EqualTo(40));
			Set(shield, "IsTraitDisabled", true);
			Set(plating, "IsTraitDisabled", false);
			UnifiedBalance.Versus(victim, rows, args, out versus);
			Assert.That(versus, Is.EqualTo(50));
		}

		/// <summary>A bare world with its actors, filled in by reflection: the table parsed from rows, one weapon, no game.</summary>
		sealed class Scene
		{
			readonly World world;
			readonly object traits;
			readonly WeaponInfo gun = (WeaponInfo)RuntimeHelpers.GetUninitializedObject(typeof(WeaponInfo));
			uint id = 1;

			public Scene(bool withTables)
			{
				traits = Activator.CreateInstance(typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true), true);
				world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
				var rules = (Ruleset)RuntimeHelpers.GetUninitializedObject(typeof(Ruleset));
				Set(rules, "Weapons", new Dictionary<string, WeaponInfo> { { "gun", gun } });
				var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				Set(map, "Rules", rules);
				Set(world, "Map", map);
				Set(world, "TraitDict", traits);
				var worldActor = Actor("world");
				Set(world, "WorldActor", worldActor);
				if (!withTables)
					return;

				var info = new UnifiedBalanceTablesInfo();
				Set(info, "Data", UnifiedBalanceTable.Parse(Rows));
				Add(worldActor, new UnifiedBalanceTables(info));
			}

			public Actor Actor(string name)
			{
				var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
				Set(actor, "World", world);
				Set(actor, "Info", new ActorInfo(name));
				Set(actor, "ActorID", id++);
				return actor;
			}

			public Armor Armor(Actor actor, string type, bool enabled)
			{
				var info = new ArmorInfo();
				Set(info, "Type", type);
				var armor = new Armor(info);
				Set(armor, "IsTraitDisabled", !enabled);
				Add(actor, armor);
				return armor;
			}

			public WarheadArgs Args(Actor shooter, int impact) =>
				new() { Weapon = gun, SourceActor = shooter, ImpactPosition = new WPos(impact, 0, 0) };

			public int Hit(Actor victim, Actor shooter, int impact, int damage, string warhead = "first", bool percentageHalf = false) =>
				UnifiedBalance.Final(victim, shooter, Args(shooter, impact), damage, warhead, percentageHalf);

			void Add(Actor actor, object trait) =>
				traits.GetType().GetMethod("AddTrait", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(traits, [actor, trait]);
		}

		static void Set(object target, string name, object value)
		{
			const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
			for (var type = target.GetType(); type != null; type = type.BaseType)
			{
				var field = type.GetField(name, Flags) ?? type.GetField($"<{name}>k__BackingField", Flags);
				if (field == null)
					continue;

				field.SetValue(target, value);
				return;
			}

			throw new MissingFieldException(target.GetType().Name, name);
		}
	}
}
