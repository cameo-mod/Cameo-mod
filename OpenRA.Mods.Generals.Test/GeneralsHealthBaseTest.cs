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
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>GeneralsHealth leaves the damage path to the engine's Health and only replaces the damage state. These tables are what the listeners are told,
	/// hit by hit, in order.</summary>
	[TestFixture]
	public sealed class GeneralsHealthBaseTest
	{
		sealed class Listener : INotifyDamage, INotifyKilled, INotifyDamageStateChanged
		{
			readonly string name;
			readonly List<string> log;
			public Action<Actor> Once;

			public Listener(string name, List<string> log)
			{
				this.name = name;
				this.log = log;
			}

			void INotifyDamage.Damaged(Actor self, AttackInfo e)
			{
				log.Add($"{name} {e.PreviousDamageState}>{e.DamageState} {e.Damage.Value}");
				var once = Once;
				Once = null;
				once?.Invoke(self);
			}

			void INotifyKilled.Killed(Actor self, AttackInfo e) { log.Add($"{name} killed"); }

			void INotifyDamageStateChanged.DamageStateChanged(Actor self, AttackInfo e)
			{
				log.Add($"{name} {e.PreviousDamageState}>{e.DamageState}");
			}
		}

		sealed class Half : IDamageModifier
		{
			int IDamageModifier.GetDamageModifier(Actor attacker, Damage damage) { return 50; }
		}

		sealed class Shield : IPhysicalStateShield
		{
			readonly List<string> log;
			int left = 300;

			public Shield(List<string> log) { this.log = log; }

			Damage IPhysicalStateShield.AbsorbDamage(Actor self, Actor attacker, Damage damage)
			{
				log.Add($"shield sees {damage.Value}");
				var taken = Math.Min(left, damage.Value);
				left -= taken;
				return new Damage(damage.Value - taken, damage.DamageTypes, damage.ProjectileType);
			}
		}

		sealed class Subject
		{
			public readonly Actor Self = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			public readonly List<string> Log = new();
			public readonly GeneralsHealth Health;
			public readonly IHealth Api;
			public readonly Listener Actor;

			public Subject(int percent = 100)
			{
				var info = new GeneralsHealthInfo();
				typeof(HealthInfo).GetField(nameof(HealthInfo.HP)).SetValue(info, 1000);
				var dict = new TypeDictionary();
				if (percent != 100)
					dict.Add(new HealthInit(percent));

				Health = new GeneralsHealth(new ActorInitializer(Self, dict), info) { RemoveOnDeath = false };
				Api = Health;
				Actor = new Listener("actor", Log);

				Set("notifyDamage", new INotifyDamage[] { Actor });
				Set("notifyDamagePlayer", new INotifyDamage[] { new Listener("player", Log) });
				Set("notifyDamageStateChanged", new INotifyDamageStateChanged[] { new Listener("state", Log) });
				Set("notifyKilled", new INotifyKilled[] { new Listener("unit", Log) });
				Set("notifyKilledPlayer", new INotifyKilled[] { new Listener("owner", Log) });
				Set("damageModifiers", Array.Empty<IDamageModifier>());
				Set("damageModifiersPlayer", Array.Empty<IDamageModifier>());
				Set("physicalStateShields", Array.Empty<IPhysicalStateShield>());
			}

			/// <summary>What Health.Created and Health.OnOwnerChanged do: assign one of its private lists.</summary>
			public void Set(string field, object value)
			{
				typeof(Health).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(Health, value);
			}

			public void Hit(int value, bool ignoreModifiers = false)
			{
				Api.InflictDamage(Self, null, new Damage(value), ignoreModifiers);
			}

			public string[] Take()
			{
				var lines = Log.Append($"hp {Health.HP}").ToArray();
				Log.Clear();
				return lines;
			}
		}

		static string[] Lines(params string[] lines) { return lines; }

		[Test]
		public void DownUpDeadAndBack()
		{
			var s = new Subject();

			s.Hit(100);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Undamaged>Light 100", "player Undamaged>Light 100", "state Undamaged>Light", "hp 900")));
			s.Hit(200);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Light>Heavy 200", "player Light>Heavy 200", "state Light>Heavy", "hp 700")));
			s.Hit(1);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Heavy>Heavy 1", "player Heavy>Heavy 1", "hp 699")));
			s.Hit(400);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Heavy>Critical 400", "player Heavy>Critical 400", "state Heavy>Critical", "hp 299")));
			s.Hit(-500);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Critical>Light -500", "player Critical>Light -500", "state Critical>Light", "hp 799")));
			s.Hit(-1000);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Light>Undamaged -1000", "player Light>Undamaged -1000", "state Light>Undamaged", "hp 1000")));
			s.Hit(5000);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Undamaged>Dead 5000", "player Undamaged>Dead 5000", "state Undamaged>Dead", "unit killed", "owner killed", "hp 0")));
			s.Hit(5);
			Assert.That(s.Take(), Is.EqualTo(Lines("hp 0")));
			s.Health.Resurrect(s.Self, null);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Dead>Undamaged -1000", "player Dead>Undamaged -1000", "state Dead>Undamaged", "hp 1000")));
			s.Health.Resurrect(s.Self, null);
			Assert.That(s.Take(), Is.EqualTo(Lines("hp 1000")));
		}

		[Test]
		public void ModifiersApplyUnlessIgnored()
		{
			var s = new Subject();
			s.Set("damageModifiers", new IDamageModifier[] { new Half() });
			s.Set("damageModifiersPlayer", new IDamageModifier[] { new Half() });

			s.Hit(1000);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Undamaged>Light 250", "player Undamaged>Light 250", "state Undamaged>Light", "hp 750")));
			s.Hit(100, true);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Light>Heavy 100", "player Light>Heavy 100", "state Light>Heavy", "hp 650")));
		}

		[Test]
		public void KillIgnoresModifiers()
		{
			var s = new Subject();
			s.Set("damageModifiers", new IDamageModifier[] { new Half() });
			s.Api.Kill(s.Self, null, default);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Undamaged>Dead 1000", "player Undamaged>Dead 1000", "state Undamaged>Dead", "unit killed", "owner killed", "hp 0")));
		}

		[Test]
		public void TheNewOwnersListenersHearTheNextHit()
		{
			var s = new Subject();
			s.Hit(100);
			s.Take();

			s.Set("notifyDamagePlayer", new INotifyDamage[] { new Listener("new owner", s.Log) });
			s.Hit(300);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Light>Heavy 300", "new owner Light>Heavy 300", "state Light>Heavy", "hp 600")));
		}

		[Test]
		public void AnOwnerChangedWhileTheHitIsToldStillAnnouncesTheState()
		{
			var s = new Subject();
			s.Actor.Once = _ => s.Set("notifyDamagePlayer", new INotifyDamage[] { new Listener("new owner", s.Log) });
			s.Hit(400);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Undamaged>Heavy 400", "new owner Undamaged>Heavy 400", "state Undamaged>Heavy", "hp 600")));
		}

		[Test]
		public void AStartingPercentageIsTheFirstPreviousState()
		{
			var s = new Subject(50);
			s.Hit(200);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Heavy>Critical 200", "player Heavy>Critical 200", "state Heavy>Critical", "hp 300")));
		}

		[Test]
		public void AStepOfTheEnginesOwnStillRuns()
		{
			var s = new Subject();
			s.Set("physicalStateShields", new IPhysicalStateShield[] { new Shield(s.Log) });

			s.Hit(100);
			Assert.That(s.Take(), Is.EqualTo(Lines("shield sees 100", "actor Undamaged>Undamaged 0", "player Undamaged>Undamaged 0", "hp 1000")));
			s.Hit(500);
			Assert.That(s.Take(), Is.EqualTo(Lines("shield sees 500", "actor Undamaged>Heavy 300", "player Undamaged>Heavy 300", "state Undamaged>Heavy", "hp 700")));
		}

		[Test]
		public void AHitFromInsideAHit()
		{
			var s = new Subject();
			s.Actor.Once = _ => s.Hit(400);
			s.Hit(100);
			Assert.That(s.Take(), Is.EqualTo(Lines(
				"actor Undamaged>Light 100",
				"actor Light>Heavy 400", "player Light>Heavy 400", "state Light>Heavy",
				"player Undamaged>Light 100", "state Undamaged>Light",
				"hp 500")));
		}

		[Test]
		public void CodeThatCallsHealthItselfIsToldTheRetailStates()
		{
			var s = new Subject();
			if ((object)s.Health is INotifyAddedToWorld added)
				added.AddedToWorld(s.Self);

			((Health)s.Health).InflictDamage(s.Self, null, new Damage(300), false);
			Assert.That(s.Take(), Is.EqualTo(Lines("actor Undamaged>Heavy 300", "player Undamaged>Heavy 300", "state Undamaged>Heavy", "hp 700")));
		}

		// The point of the class: no copy of the damage path. Each of the three calls the engine's method of the same name.
		[TestCase(nameof(Health.InflictDamage))]
		[TestCase(nameof(Health.Kill))]
		[TestCase(nameof(Health.Resurrect))]
		public void TheEnginesMethodIsCalled(string name)
		{
			var ours = typeof(GeneralsHealth).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
			var theirs = typeof(Health).GetMethod(name, BindingFlags.Instance | BindingFlags.Public);
			var il = ours.GetMethodBody().GetILAsByteArray();

			// 0x28 is "call", followed by the method's token
			var calls = Enumerable.Range(0, il.Length - 4).Any(i => il[i] == 0x28 && IsMethod(ours.Module, BitConverter.ToInt32(il, i + 1), theirs));
			Assert.That(calls, Is.True);
		}

		static bool IsMethod(Module module, int token, MethodInfo method)
		{
			try
			{
				var found = module.ResolveMethod(token);
				return found.Name == method.Name && found.DeclaringType == method.DeclaringType;
			}
			catch (ArgumentException)
			{
				return false;
			}
		}

		[Test]
		public void NothingIsAddedToTheSyncHash()
		{
			const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
			var synced = typeof(GeneralsHealth).GetMembers(Declared).Where(m => m.GetCustomAttributes().Any(a => a.GetType().Name == "VerifySyncAttribute"));
			Assert.That(synced, Is.Empty);
		}
	}
}
