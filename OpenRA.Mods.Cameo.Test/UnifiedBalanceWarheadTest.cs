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

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>Whole hits through the warheads themselves, in a bare world filled in by reflection like that of UnifiedBalanceTest.</summary>
	[TestFixture]
	public sealed class UnifiedBalanceWarheadTest
	{
		// Every layer at 100. The target has armor number 40, the shooter's and the weapon's factors are 1.
		const string Rows = "U\tshooter\tMedium\tVehicle\tTank\t30\tTank\t1000000\nU\ttarget\tHeavy\tVehicle\tTank\t40\tTank\t1000000\n"
			+ "W\tgun\tTank\t1000000\tExplosive\tCannon\tTank\nT\t0\tExplosive\tHeavy\t100\nT\t1\tCannon\tVehicle\t100\nT\t2\tTank\tTank\t100\n";

		// The warhead's own ring loop (ApplyRing): Ticks rings TickDelay apart, each with Damage x (100 / Ticks) percent.
		[Test]
		public void TenRingsOfOneImpactPayTheFixedPartOnce()
		{
			var scene = new Scene(true);
			var shooter = scene.Actor("shooter");
			var victim = scene.Actor("target", 100000);
			var single = scene.Warhead<AreaDamageWarhead>(("Damage", 8000));
			var ringed = scene.Warhead<AreaDamageWarhead>(("Damage", 8000), ("Ticks", 10), ("TickDelay", 3));
			scene.Gun(ringed);

			var once = scene.Ring(single, victim, shooter, 100, 0, 1);
			var rings = 0;
			for (var tick = 0; tick < 10; tick++)
				rings += scene.Ring(ringed, victim, shooter, 200 + 3 * tick, tick, 2);

			// 8000 / 1.4 less 400. If every ring lost 400, it would be ten times 571 - 400.
			Assert.That(once, Is.EqualTo(5314));
			Assert.That(rings, Is.EqualTo(once).Within(10), "one impact, split into ten rings (each ring rounds down on its own)");
		}

		[Test]
		public void ARowOfZeroIsStillImmunityOnACoveredHit()
		{
			foreach (var withTables in new[] { false, true })
			{
				var scene = new Scene(withTables);
				var shooter = scene.Actor("shooter");
				var victim = scene.Actor("target");
				scene.Armor(victim, "Heavy");
				scene.Armor(victim, "GenTankArmor_Heavy");
				var rows = new Dictionary<string, int> { { "Heavy", 100 }, { "GenTankArmor_Heavy", 0 } }.ToFrozenDictionary();
				var warhead = scene.Warhead<OpenRA.Mods.Cameo.Warheads.SpreadDamageWarhead>(("Damage", 12500), ("Versus", rows));
				scene.Gun(warhead);

				Assert.That(scene.Hit(warhead, victim, shooter, []), Is.Zero, withTables ? "with the tables" : "without the tables");
			}
		}

		// japan_shogunexecutioner's sword on the CABAL Core Defender (6,880,000 health in 801): 30,000 basis points of
		// health, firepower 50 (GlobalBuffs) x 140 (elite) x 150 (chaos gas). The old rows (12% vs Superheavy) stay far below
		// the int limit; a covered hit drops them and the first product is 2,167,200,000.
		[Test]
		public void TheFoldedPercentageHalfStaysInTheIntRange()
		{
			foreach (var withTables in new[] { false, true })
			{
				var scene = new Scene(withTables);
				var shooter = scene.Actor("shooter");
				var victim = scene.Actor("target", 6880000);
				scene.Armor(victim, "Superheavy");
				var sword = scene.Warhead<AreaDamageWarhead>(("Damage", 600000), ("PercentageScale", 10000),
					("PercentageVersus", new Dictionary<string, int> { { "Superheavy", 12 } }));
				scene.Gun(sword);

				Assert.DoesNotThrow(() => scene.Hit(sword, victim, shooter, [50, 140, 150]), withTables ? "with the tables" : "without the tables");
			}
		}

		// The public question for bots: dalekcannon_elite (35,100 basis points) on the Core Defender.
		[Test]
		public void TryWorthAnswersForALargePercentageOfALargeUnit()
		{
			var scene = new Scene(true);
			var dalek = scene.Warhead<AreaDamageWarhead>(("Damage", 702000), ("PercentageScale", 10000));
			scene.Gun(dalek);
			var rules = scene.Rules(("target", 6880000), ("shooter", 0));

			Assert.DoesNotThrow(() => UnifiedBalance.TryWorth(rules, rules.Actors["shooter"], scene.Weapon, rules.Actors["target"], out _));
		}

		public class FakeActorMap : DispatchProxy
		{
			public Actor[] Actors;

			protected override object Invoke(MethodInfo targetMethod, object[] args) => targetMethod.Name switch
			{
				"get_LargestActorRadius" => new WDist(1024),
				"ActorsInBox" => Actors,
				_ => throw new NotSupportedException(targetMethod.Name)
			};
		}

		public class FakeSpace : DispatchProxy
		{
			protected override object Invoke(MethodInfo targetMethod, object[] args) => targetMethod.Name == "get_CenterPosition"
				? WPos.Zero
				: throw new NotSupportedException(targetMethod.Name);
		}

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

		sealed class Scene
		{
			readonly World world;
			readonly object traits;
			readonly Ruleset rules;
			readonly UnifiedBalanceTablesInfo tablesInfo;
			readonly WeaponInfo gun = (WeaponInfo)RuntimeHelpers.GetUninitializedObject(typeof(WeaponInfo));
			uint id = 1;

			public Scene(bool withTables)
			{
				traits = Activator.CreateInstance(typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true), true);
				world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
				rules = (Ruleset)RuntimeHelpers.GetUninitializedObject(typeof(Ruleset));
				Set(rules, "Weapons", new Dictionary<string, WeaponInfo> { { "gun", gun } });
				var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				Set(map, "Rules", rules);
				Set(world, "Map", map);
				Set(world, "TraitDict", traits);
				var worldActor = Actor("world");
				Set(world, "WorldActor", worldActor);
				if (!withTables)
					return;

				tablesInfo = new UnifiedBalanceTablesInfo();
				Set(tablesInfo, "Data", UnifiedBalanceTable.Parse(Rows));
				Add(worldActor, new UnifiedBalanceTables(tablesInfo));
			}

			public WeaponInfo Weapon => gun;

			public Actor Actor(string name, int health = 0)
			{
				var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
				Set(actor, "World", world);
				Set(actor, "Info", health > 0 ? new ActorInfo(name, Health(health)) : new ActorInfo(name));
				Set(actor, "ActorID", id++);
				Set(actor, "health", new Recorder());
				Place(actor);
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

			public T Warhead<T>(params (string Field, object Value)[] fields)
				where T : DamageWarhead, new()
			{
				var warhead = new T();
				foreach (var (field, value) in fields)
					Set(warhead, field, value);

				(warhead as IRulesetLoaded<WeaponInfo>)?.RulesetLoaded(null, null);
				return warhead;
			}

			public void Gun(params IWarhead[] warheads)
			{
				Set(gun, "Warheads", ImmutableArray.Create(warheads));
				Set(gun, "ValidTargets", new BitSet<TargetableType>("Ground"));
			}

			static HitShape Shape()
			{
				var shape = (HitShape)RuntimeHelpers.GetUninitializedObject(typeof(HitShape));
				Set(shape, "Info", new HitShapeInfo());
				return shape;
			}

			/// <summary>One ring at one world tick, through ApplyRing, with the victim at the impact.</summary>
			public int Ring(AreaDamageWarhead warhead, Actor victim, Actor shooter, int worldTick, int tick, int impact)
			{
				var map = DispatchProxy.Create<IActorMap, FakeActorMap>();
				((FakeActorMap)(object)map).Actors = [victim];
				Set(world, "ActorMap", map);
				Set(world, "WorldTick", worldTick);

				var args = new WarheadArgs { Weapon = gun, SourceActor = shooter, ImpactPosition = new WPos(impact, 0, 0), DamageModifiers = [] };
				var health = (Recorder)Get(victim, "health");
				var before = health.Total;
				typeof(AreaDamageWarhead).GetMethod("ApplyRing", BindingFlags.Instance | BindingFlags.NonPublic)
					.Invoke(warhead, [world, WPos.Zero, shooter, args, tick]);

				return health.Total - before;
			}

			/// <summary>What ApplyRing asks of an actor: a player, a place, target types and a round hit shape.</summary>
			static void Place(Actor actor)
			{
				Set(actor, "Owner", RuntimeHelpers.GetUninitializedObject(typeof(Player)));
				Set(actor, "OccupiesSpace", DispatchProxy.Create<IOccupySpace, FakeSpace>());

				var targetInfo = new TargetableInfo();
				Set(targetInfo, "TargetTypes", new BitSet<TargetableType>("Ground"));
				var targetable = (Targetable)RuntimeHelpers.GetUninitializedObject(typeof(Targetable));
				Set(targetable, "Info", targetInfo);
				Set(actor, "Targetables", new ITargetable[] { targetable });

				var shapeInfo = new HitShapeInfo();
				Set(shapeInfo, "Type", new OpenRA.Mods.Common.HitShapes.CircleShape(new WDist(500)));
				var shape = (HitShape)RuntimeHelpers.GetUninitializedObject(typeof(HitShape));
				Set(shape, "Info", shapeInfo);
				Set(actor, "EnabledTargetablePositions", new ITargetablePositions[] { shape });
			}

			/// <summary>A direct hit: InflictDamage, which for an AreaDamage warhead includes its percentage half.</summary>
			public int Hit(DamageWarhead warhead, Actor victim, Actor shooter, int[] modifiers) =>
				Call(warhead, "InflictDamage", victim, shooter, 1, modifiers);

			int Call(DamageWarhead warhead, string method, Actor victim, Actor shooter, int impact, int[] modifiers)
			{
				var args = new WarheadArgs { Weapon = gun, SourceActor = shooter, ImpactPosition = new WPos(impact, 0, 0), DamageModifiers = modifiers };
				var health = (Recorder)Get(victim, "health");
				var before = health.Total;
				var target = warhead.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic, null,
					[typeof(Actor), typeof(Actor), typeof(HitShape), typeof(WarheadArgs)], null);
				try
				{
					target.Invoke(warhead, [victim, shooter, Shape(), args]);
				}
				catch (TargetInvocationException e)
				{
					System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
				}

				return health.Total - before;
			}

			public Ruleset Rules(params (string Name, int Health)[] units)
			{
				var actors = units.ToDictionary(u => u.Name, u =>
				{
					var targetable = new TargetableInfo();
					Set(targetable, "TargetTypes", new BitSet<TargetableType>("Ground"));
					Set(targetable, "EnabledByDefault", true);
					return new ActorInfo(u.Name, targetable, Health(u.Health));
				});

				actors["world"] = tablesInfo != null ? new ActorInfo("world", tablesInfo) : new ActorInfo("world");
				Set(rules, "Actors", new ActorInfoDictionary(actors));
				return rules;
			}

			static HealthInfo Health(int hp)
			{
				var info = new HealthInfo();
				Set(info, "HP", hp);
				return info;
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



