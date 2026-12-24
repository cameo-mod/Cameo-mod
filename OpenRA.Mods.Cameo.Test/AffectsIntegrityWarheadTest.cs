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
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.HitShapes;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CP90 (ChatGPT_08_09 row CP90): AffectsIntegrityWarhead computed the modified damage and then drained the
	// Integrity pool with the raw Damage. These tests run an engine-backed world (reflection is used only where the
	// engine keeps Actor, TraitDictionary and the actor map internal). They observe Integrity.Strength.
	// Not covered yet: a disabled or paused Integrity is ignored. That needs condition plumbing that is not set up here.
	[TestFixture]
	public sealed class AffectsIntegrityWarheadTest
	{
		public sealed class Probe : AffectsIntegrityWarhead
		{
			public void Inflict(Actor victim, WarheadArgs args)
			{
				var shape = victim.TraitsImplementing<HitShape>().Single();
				InflictDamage(victim, victim, shape, args);
			}
		}

		public class NoActorMap : DispatchProxy
		{
			protected override object Invoke(MethodInfo method, object[] args) =>
				method.Name == "ActorsInBox" ? new List<Actor>() : throw new NotSupportedException(method.Name);
		}

		[TestCase(50, 100, 7000)] // base 14000 x modifier 50% -> drain 7000, not the raw 14000
		[TestCase(0, 100, 0)]     // modifier 0 -> damage 0 -> no drain
		[TestCase(50, 50, 3500)]  // Heavy Versus 50% x modifier 50% -> drain 3500
		public void DrainIsTheModifiedDamage(int modifier, int versusHeavy, int expectedDrain)
		{
			var warhead = FieldLoader.Load<Probe>(new MiniYaml("", new[]
			{
				new MiniYamlNode("Damage", "14000"),
				new MiniYamlNode("Versus", new MiniYaml("", new[] { new MiniYamlNode("Heavy", versusHeavy.ToString()) })),
			}));

			var world = NewWorld(out var owner);
			// Health.Created reads Owner.PlayerActor, so the owner needs a player actor first.
			Set(owner, "PlayerActor", NewActor(world, "player", owner));
			var victim = NewActor(world, "victim", owner);

			var integrity = victim.Trait<Integrity>();
			var before = integrity.Strength;
			warhead.Inflict(victim, new WarheadArgs { DamageModifiers = new[] { modifier } });

			Assert.That(before - integrity.Strength, Is.EqualTo(expectedDrain));
		}

		static Actor NewActor(World world, string name, Player owner)
		{
			const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			var ctor = typeof(Actor).GetConstructor(Any, null, new[] { typeof(World), typeof(string), typeof(TypeDictionary) }, null)
				?? throw new MissingMethodException(typeof(Actor).FullName, ".ctor(World, string, TypeDictionary)");
			var actor = (Actor)ctor.Invoke(new object[] { world, name, new TypeDictionary { new OwnerInit(owner) } });

			var initialize = typeof(Actor).GetMethod("Initialize", Any, null, new[] { typeof(bool) }, null)
				?? throw new MissingMethodException(typeof(Actor).FullName, "Initialize(bool)");
			initialize.Invoke(actor, new object[] { false });

			var inWorld = typeof(Actor).GetProperty("IsInWorld", Any)
				?? throw new MissingMemberException(typeof(Actor).FullName, "IsInWorld");
			inWorld.SetValue(actor, true);

			return actor;
		}

		static World NewWorld(out Player owner)
		{
			Log.AddChannel("debug", null);
			owner = MakePlayer("own", "enemy");

			var victimInfo = new ActorInfo("victim",
				Info<HealthInfo>(("HP", 14000)),
				Info<ArmorInfo>(("Type", "Heavy")),
				Info<BodyOrientationInfo>(),
				Info<HitShapeInfo>(("Type", new CircleShape(new WDist(100)))),
				Info<IntegrityInfo>(("MaxStrength", 100000), ("MaxPercentageStrength", 0),
					("InitialStrength", 0), ("InitialPercentageStrength", 0)));

			var actors = new Dictionary<string, ActorInfo> { ["victim"] = victimInfo };
			var weapons = new Dictionary<string, WeaponInfo>();
			var rules = new Ruleset(actors, weapons, null, null, null, null, null, null);

			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "TraitDict", NewTraitDictionary());
			var frameEnd = new Queue<Action<World>>();
			Set(world, "frameEndActions", frameEnd);
			var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
			typeof(Map).GetProperty("Rules").SetValue(map, rules);
			Set(world, "Map", map);
			Set(world, "SharedRandom", new MersenneTwister(17));
			Set(world, "ActorMap", DispatchProxy.Create<IActorMap, NoActorMap>());
			while (frameEnd.Count > 0)
				frameEnd.Dequeue()(world);

			return world;
		}

		static object NewTraitDictionary()
		{
			// TraitDictionary is internal to the engine; World only needs an instance in its TraitDict field.
			var type = typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true);
			return Activator.CreateInstance(type, true);
		}

		static Player MakePlayer(string name, string enemy)
		{
			var p = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			Set(p, "Playable", true);
			Set(p, "IsBot", true);
			Set(p, "Faction", new FactionInfo());
			p.PlayerMask = new LongBitSet<PlayerBitMask>(name);
			p.EnemyPlayersMask = new LongBitSet<PlayerBitMask>(enemy);
			return p;
		}

		static T Info<T>(params (string Key, object Value)[] fields)
			where T : new()
		{
			var info = new T();
			foreach (var (key, value) in fields)
				Set(info, key, value);
			return info;
		}

		static void Set(object obj, string name, object value)
		{
			for (var t = obj.GetType(); t != null; t = t.BaseType)
			{
				// World's settable members are auto-properties (LEAK_CUT_01), so fall back to the backing field.
				var field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
					?? t.GetField($"<{name}>k__BackingField", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (field != null)
				{
					field.SetValue(obj, value);
					return;
				}
			}

			throw new MissingFieldException(obj.GetType().FullName, name);
		}
	}
}
