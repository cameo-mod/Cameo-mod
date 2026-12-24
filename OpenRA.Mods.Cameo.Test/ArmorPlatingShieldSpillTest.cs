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
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common.HitShapes;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// SHIELD-SPILL-01: one hit goes shield, then plating, then health, each charged point for point.
	// Real engine actors, so Health, Shielded and ArmorPlating call each other as in the game.
	// Every layer case runs with both trait orders.
	[TestFixture]
	public sealed class ArmorPlatingShieldSpillTest
	{
		// Records what each damage event reports to the target.
		public sealed class ProbeInfo : TraitInfo
		{
			public override object Create(ActorInitializer init) => new Probe();
		}

		public sealed class Probe : INotifyDamage
		{
			public readonly List<int> Events = new();

			void INotifyDamage.Damaged(Actor self, AttackInfo e) => Events.Add(e.Damage.Value);
		}

		sealed class Unit
		{
			public Actor Victim;
			public Actor Attacker;

			public int Pool => Victim.Trait<PhysicalState>().Value;

			public void Hit(int damage) => Victim.InflictDamage(Attacker, new Damage(damage));

			public void HitIgnoringModifiers(int damage) =>
				Victim.Trait<Health>().InflictDamage(Victim, Attacker, new Damage(damage), true);

			public void AssertState(int health, int shield, int plating)
			{
				Assert.That(Victim.Trait<Health>().HP, Is.EqualTo(health), "health");
				Assert.That(Victim.Trait<Shielded>().Strength, Is.EqualTo(shield), "shield");
				Assert.That(Victim.Trait<ArmorPlating>().Strength, Is.EqualTo(plating), "plating");
			}
		}

		[Test]
		public void SpillGoesToPlatingThenHealth([Values] bool shieldFirst)
		{
			var unit = NewUnit(shieldFirst);
			unit.Hit(400);
			unit.AssertState(950, 0, 0);
		}

		[Test]
		public void PlatingSavesAUnitWithLessHealthThanTheSpill([Values] bool shieldFirst)
		{
			var unit = NewUnit(shieldFirst, hp: 100);
			unit.Hit(400);
			unit.AssertState(50, 0, 0);
			Assert.That(unit.Victim.IsDead, Is.False);
		}

		[Test]
		public void LargePlatingKeepsWhatTheSpillDidNotUse([Values] bool shieldFirst)
		{
			var unit = NewUnit(shieldFirst, plating: 500);
			unit.Hit(400);
			unit.AssertState(1000, 0, 300);
		}

		[Test]
		public void ExactShieldBreakChargesNoPlating([Values] bool shieldFirst)
		{
			var unit = NewUnit(shieldFirst);
			unit.Hit(200);
			unit.AssertState(1000, 0, 150);
		}

		[Test]
		public void SurvivingShieldChargesNoPlating([Values] bool shieldFirst)
		{
			// Shielded itself rounds a hit down to the hundred.
			var unit = NewUnit(shieldFirst);
			unit.Hit(150);
			unit.AssertState(1000, 100, 150);
		}

		[Test]
		public void BlockedExcessChargesNoPlating([Values] bool shieldFirst)
		{
			var unit = NewUnit(shieldFirst, block: true);
			unit.Hit(400);
			unit.AssertState(1000, 0, 150);
		}

		[Test]
		public void HitAfterTheBreakIsANormalPlatingHit([Values] bool shieldFirst)
		{
			var unit = NewUnit(shieldFirst, plating: 500);
			unit.Hit(400);
			unit.Hit(400);
			unit.AssertState(900, 0, 0);
		}

		[Test]
		public void NormalPlatingHitsKeepTheirResult([Values] bool shieldFirst)
		{
			var large = NewUnit(shieldFirst, shield: 0);
			large.Hit(400);
			large.AssertState(750, 0, 0);

			var small = NewUnit(shieldFirst, shield: 0);
			small.Hit(100);
			small.AssertState(1000, 0, 50);
		}

		[Test]
		public void OtherDamageModifiersApplyOnce([Values] bool shieldFirst)
		{
			var spill = NewUnit(shieldFirst, modifier: 50);
			spill.Hit(800);
			spill.AssertState(950, 0, 0);

			var normal = NewUnit(shieldFirst, shield: 0, plating: 500, modifier: 50);
			normal.Hit(400);
			normal.AssertState(1000, 0, 300);
		}

		[Test]
		public void PlatingActsBeforeHealthIsReduced([Values] bool shieldFirst)
		{
			var unit = NewUnit(shieldFirst, hp: 3, shield: 0, plating: 500);
			unit.Hit(400);
			unit.AssertState(3, 0, 100);
		}

		[Test]
		public void TargetIsToldOfEveryHit()
		{
			// All taken by the plating: the 1% value, so the target still reacts.
			var absorbed = NewUnit(true, shield: 0, plating: 500);
			absorbed.Hit(400);
			Assert.That(absorbed.Victim.Trait<Probe>().Events, Is.EqualTo(new[] { 4 }));

			// Partly taken: what reaches health, once.
			var partly = NewUnit(true, shield: 0);
			partly.Hit(400);
			Assert.That(partly.Victim.Trait<Probe>().Events, Is.EqualTo(new[] { 250 }));
		}

		// The spill is not a second shot: it reports only what reaches health, which experience is paid on.
		[Test]
		public void SpillReportsOnlyWhatReachesHealth([Values] bool shieldFirst, [Values(199, 200, 201)] int plating)
		{
			var unit = NewUnit(shieldFirst, plating: plating);
			unit.Hit(400);
			unit.AssertState(plating == 199 ? 999 : 1000, 0, plating == 201 ? 1 : 0);

			// The shot, the shield's refund of it, then the spill.
			Assert.That(unit.Victim.Trait<Probe>().Events, Is.EqualTo(new[] { 4, -4, plating == 199 ? 1 : 0 }));
		}

		[Test]
		public void DamageWithModifiersIgnoredSkipsPlating([Values] bool shieldFirst)
		{
			var unit = NewUnit(shieldFirst, shield: 0);
			unit.HitIgnoringModifiers(100);
			unit.AssertState(900, 0, 150);
		}

		[Test]
		public void EstimateOnOneSideOnlyKeepsBothSidesEqual([Values] bool shieldFirst)
		{
			var host = NewUnit(shieldFirst, shield: 0);
			var peer = NewUnit(shieldFirst, shield: 0);

			// Only the host runs a bot estimate, for the same attacker in the same tick as the hit.
			foreach (var modifier in host.Victim.TraitsImplementing<IDamageModifier>())
				modifier.GetDamageModifier(host.Attacker, new Damage(5000));

			foreach (var unit in new[] { host, peer })
			{
				unit.HitIgnoringModifiers(10);
				unit.AssertState(990, 0, 150);
				unit.Hit(400);
				unit.AssertState(740, 0, 0);
			}
		}

		[Test]
		public void KillStillKills([Values] bool shieldFirst, [Values(0, 200)] int shield)
		{
			var unit = NewUnit(shieldFirst, shield: shield, plating: 5000);
			unit.Victim.Kill(unit.Attacker);
			Assert.That(unit.Victim.IsDead, Is.True);
		}

		[Test]
		public void ModifierQueryWithoutDamageIsNeutral()
		{
			var unit = NewUnit(true, shield: 0);
			IDamageModifier plating = unit.Victim.Trait<ArmorPlating>();
			Assert.That(plating.GetDamageModifier(unit.Attacker, null), Is.EqualTo(100));
		}

		// Physical state shields stay in front of both layers.
		[Test]
		public void PhysicalShieldAbsorbingEverythingLeavesThePlating([Values] bool providerFirst)
		{
			var unit = NewUnit(true, shield: 0, pool: 1000, providerFirst: providerFirst);
			unit.Hit(400);
			unit.AssertState(1000, 0, 150);
			Assert.That(unit.Pool, Is.EqualTo(996), "pool after the hit");

			unit.HitIgnoringModifiers(100);
			unit.AssertState(1000, 0, 150);
			Assert.That(unit.Pool, Is.EqualTo(896), "pool after the ignored damage");
		}

		[Test]
		public void PlatingTakesWhatThePhysicalShieldDidNot([Values] bool providerFirst)
		{
			// The pool stops half of the 1% value, so the plating gets half of the hit.
			var unit = NewUnit(true, shield: 0, pool: 2, providerFirst: providerFirst);
			unit.Hit(400);
			unit.AssertState(950, 0, 0);
			Assert.That(unit.Pool, Is.EqualTo(0), "pool");
		}

		[Test]
		public void PhysicalShieldAlsoSeesWhatPassesThePlating([Values] bool providerFirst)
		{
			// A pool of 2 scaled to 1000 health never drains. The receiver and the provider
			// each take 2 per pass: 8 -> 4, the plating passes on 250, then 250 -> 246.
			var unit = NewUnit(true, shield: 0, pool: 2, relativePool: true, providerFirst: providerFirst);
			unit.Hit(800);
			unit.AssertState(754, 0, 0);
		}

		[Test]
		public void PhysicalShieldSeesTheShieldOverflowOnce([Values] bool providerFirst)
		{
			var unit = NewUnit(true, pool: 2, relativePool: true, providerFirst: providerFirst);
			unit.Hit(800);
			unit.AssertState(954, 0, 0);
		}

		static Unit NewUnit(bool shieldFirst, int hp = 1000, int shield = 200, int plating = 150,
			bool block = false, int modifier = 100, int pool = 0, bool relativePool = false, bool providerFirst = false)
		{
			Log.AddChannel("debug", null);

			var shieldInfo = Info<ShieldedInfo>(("MaxStrength", Math.Max(shield, 1)), ("InitialStrength", shield),
				("BlockExcessDamage", block));
			var platingInfo = Info<ArmorPlatingInfo>(("MaxStrength", plating), ("MaxPercentageStrength", 0));

			var traits = new List<TraitInfo>
			{
				Info<HealthInfo>(("HP", hp)),
				Info<BodyOrientationInfo>(),
				Info<HitShapeInfo>(("Type", new CircleShape(new WDist(100)))),
				new ProbeInfo(),
			};

			traits.Add(shieldFirst ? (TraitInfo)shieldInfo : platingInfo);
			traits.Add(shieldFirst ? (TraitInfo)platingInfo : shieldInfo);

			if (modifier != 100)
				traits.Add(Info<DamageMultiplierInfo>(("Modifier", modifier)));

			if (pool > 0)
			{
				// The provider depends on PhysicalState and is always built last, so the receiver is
				// the one that can stand before or after the plating.
				var receiver = Info<ReceivesShieldFromProviderInfo>(("PhysicalStateName", "AlliedShield"));
				traits.Insert(providerFirst ? traits.IndexOf(platingInfo) : traits.IndexOf(platingInfo) + 1, receiver);
				traits.Add(Info<PhysicalStateInfo>(("Name", "AlliedShield"), ("MaxValue", pool),
					("InitialValue", pool), ("RelativeToHealth", relativePool)));
				traits.Add(Info<ProvidesShieldFromPhysicalStateInfo>(("PhysicalStateName", "AlliedShield")));
			}

			var actors = new Dictionary<string, ActorInfo>
			{
				["victim"] = new ActorInfo("victim", traits.ToArray()),
				["attacker"] = new ActorInfo("attacker"),
			};

			var rules = new Ruleset(actors, new Dictionary<string, WeaponInfo>(), null, null, null, null, null, null);
			var world = NewWorld(rules);
			var owner = MakePlayer("own", "enemy");

			// Health.Created reads Owner.PlayerActor, so the owner needs a player actor first.
			Set(owner, "PlayerActor", NewActor(world, "player", owner));

			var unit = new Unit
			{
				Victim = NewActor(world, "victim", owner),
				Attacker = NewActor(world, "attacker", owner),
			};

			var layers = unit.Victim.TraitsImplementing<IDamageModifier>().Where(t => t is Shielded || t is ArmorPlating);
			Assert.That(layers.First() is Shielded, Is.EqualTo(shieldFirst), "trait order");

			if (pool > 0)
			{
				var ticking = unit.Victim.TraitsImplementing<ITick>().Where(t => t is ReceivesShieldFromProvider || t is ArmorPlating);
				Assert.That(ticking.First() is ReceivesShieldFromProvider, Is.EqualTo(providerFirst), "provider order");

				INotifyAddedToWorld provider = unit.Victim.Trait<ProvidesShieldFromPhysicalState>();
				provider.AddedToWorld(unit.Victim);
			}

			return unit;
		}

		static World NewWorld(Ruleset rules)
		{
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));

			// TraitDictionary is internal to the engine; World only needs an instance in its TraitDict field.
			var traitDictionary = typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true);
			Set(world, "TraitDict", Activator.CreateInstance(traitDictionary, true));
			Set(world, "frameEndActions", new Queue<Action<World>>());

			var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
			typeof(Map).GetProperty("Rules").SetValue(map, rules);
			Set(world, "Map", map);
			Set(world, "SharedRandom", new MersenneTwister(17));

			return world;
		}

		static Actor NewActor(World world, string name, OpenRA.Player owner)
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

		static OpenRA.Player MakePlayer(string name, string enemy)
		{
			var p = (OpenRA.Player)RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Player));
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
				var field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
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
