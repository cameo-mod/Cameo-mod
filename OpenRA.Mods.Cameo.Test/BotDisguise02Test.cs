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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using ModularBot = OpenRA.Mods.Cameo.Traits.ModularBot;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-DISGUISE-02: what a computer player counts also goes by the rule AutoTarget uses (one test for each kind of count: danger, an
	// enemy nearby, threat and army strength), and while it does not see a unit, what it last saw of its disguise stands.
	[TestFixture]
	public class BotDisguise02Test
	{
		sealed class Disguised : IEffectiveOwner
		{
			public Player As;
			bool IEffectiveOwner.Disguised => As != null;
			Player IEffectiveOwner.Owner => As;
		}

		sealed class Body : ITargetable
		{
			BitSet<TargetableType> ITargetable.TargetTypes => new("Ground");
			bool ITargetable.TargetableBy(Actor self, Actor byActor) => true;
			bool ITargetable.RequiresForceFire => false;
		}

		sealed class Seen : IDefaultVisibility
		{
			bool IDefaultVisibility.IsVisible(Actor self, Player byPlayer) => true;
		}

		/// <summary>Sight that a test gives and takes.</summary>
		sealed class Sight : IDefaultVisibility
		{
			public bool Has = true;
			bool IDefaultVisibility.IsVisible(Actor self, Player byPlayer) => Has;
		}

		sealed class Standing : IOccupySpace
		{
			WPos IOccupySpace.CenterPosition => WPos.Zero;
			CPos IOccupySpace.TopLeft => CPos.Zero;
			(CPos Cell, SubCell SubCell)[] IOccupySpace.OccupiedCells() => Array.Empty<(CPos, SubCell)>();
		}

		/// <summary>An actor map that returns the given actors for every box.</summary>
		public class Around : DispatchProxy
		{
			internal readonly List<Actor> Here = new();

			protected override object Invoke(MethodInfo targetMethod, object[] args)
			{
				if (targetMethod.Name == nameof(IActorMap.ActorsInBox))
					return Here;

				throw new NotSupportedException(targetMethod.Name);
			}
		}

		Player bot, enemy;
		World world;
		Around around;

		[SetUp]
		public void SetUp()
		{
			bot = NewPlayer("bot", "foe");
			enemy = NewPlayer("foe", "bot");
			Set(bot, "PlayerActor", NewActor(bot, new ActorInfo("player")));

			world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			var map = DispatchProxy.Create<IActorMap, Around>();
			around = (Around)(object)map;
			Set(world, "ActorMap", map);
		}

		[Test]
		public void ADisguisedEnemyAddsNoDangerUntilTheDisguiseIsGone()
		{
			var counts = (Func<(Actor Unit, Player Judged), Actor, bool>)typeof(EngineerBotModule)
				.GetField("DangerCounts", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
			var engineer = NewActor(bot, new ActorInfo("engineer"));
			var guard = NewEnemy(new ActorInfo("guard"), bot);

			Assert.That(counts((guard, enemy), engineer), Is.False);

			Set(guard, "EffectiveOwner", new Disguised());
			Assert.That(counts((guard, enemy), engineer), Is.True);
		}

		[Test]
		public void ADisguisedEnemyIsNoEnemyNearTheBase()
		{
			var builder = (BaseBuilderBotModuleCA)RuntimeHelpers.GetUninitializedObject(typeof(BaseBuilderBotModuleCA));
			Set(builder, "player", bot);
			Set(builder, "Info", new BaseBuilderBotModuleCAInfo());

			Assert.That(builder.IsEnemyGroundUnit(NewEnemy(new ActorInfo("spy"), bot)), Is.False);
			Assert.That(builder.IsEnemyGroundUnit(NewEnemy(new ActorInfo("spy"), null)), Is.True);
		}

		[Test]
		public void ADisguisedEnemyIsNoThreatToAGarrison()
		{
			var module = (GarrisonDefenseBotModule)RuntimeHelpers.GetUninitializedObject(typeof(GarrisonDefenseBotModule));
			Set(module, "world", world);
			Set(module, "Info", new GarrisonDefenseBotModuleInfo());
			var assess = typeof(GarrisonDefenseBotModule).GetMethod("AssessNeed", BindingFlags.Instance | BindingFlags.NonPublic);
			var garrison = NewActor(bot, new ActorInfo("bunker"));

			var armor = new ArmorInfo();
			Set(armor, "Type", "Heavy");
			var tank = new ActorInfo("tank", armor);

			around.Here.Add(NewEnemy(tank, bot));
			Assert.That(assess.Invoke(module, new object[] { garrison, bot }).ToString(), Is.EqualTo("None"));

			around.Here[0] = NewEnemy(tank, null);
			Assert.That(assess.Invoke(module, new object[] { garrison, bot }).ToString(), Is.EqualTo("AntiArmor"));
		}

		[Test]
		public void ADisguisedEnemyAddsNothingToTheStrengthGuardingATarget()
		{
			var engineers = (EngineerBotModule)RuntimeHelpers.GetUninitializedObject(typeof(EngineerBotModule));
			Set(engineers, "world", world);
			Set(engineers, "player", bot);
			Set(engineers, "Info", new EngineerBotModuleInfo());
			var value = typeof(EngineerBotModule).GetMethod("DefenceValue", BindingFlags.Instance | BindingFlags.NonPublic);
			var derrick = NewActor(enemy, new ActorInfo("derrick"));

			var cost = new ValuedInfo();
			Set(cost, "Cost", 700);
			var turret = new ActorInfo("turret", new AttackFrontalInfo(), cost);

			around.Here.Add(NewEnemy(turret, bot));
			Assert.That(value.Invoke(engineers, new object[] { derrick }), Is.EqualTo(0));

			around.Here[0] = NewEnemy(turret, null);
			Assert.That(value.Invoke(engineers, new object[] { derrick }), Is.EqualTo(700));
		}

		[Test]
		public void ASquadKeepsATargetThatDisguisesOutOfSight()
		{
			var spy = new Watched(this, null);
			var squad = NewSquad(Target.FromActor(spy.Actor));
			spy.Look();

			spy.Sight.Has = false;
			spy.Wear(bot);
			spy.Look();
			Assert.That(squad.IsTargetValid, Is.True);
		}

		[Test]
		public void ASquadDropsADisguisedTargetWhenItSeesItAgain()
		{
			var spy = new Watched(this, null);
			var squad = NewSquad(Target.FromActor(spy.Actor));
			spy.Look();

			spy.Sight.Has = false;
			spy.Wear(bot);
			spy.Look();
			spy.Sight.Has = true;
			spy.Look();
			Assert.That(squad.IsTargetValid, Is.False);
		}

		[Test]
		public void ADisguiseTakenOffOutOfSightChangesNothingUntilSeen()
		{
			var spy = new Watched(this, bot);
			var squad = NewSquad(Target.FromActor(spy.Actor));
			spy.Look();

			spy.Sight.Has = false;
			spy.Wear(null);
			spy.Look();
			Assert.That(squad.IsTargetValid, Is.False);

			spy.Sight.Has = true;
			spy.Look();
			Assert.That(squad.IsTargetValid, Is.True);
		}

		[Test]
		public void AnEnemyNeverSeenIsNotJudgedByItsDisguise()
		{
			var spy = new Watched(this, bot);
			spy.Sight.Has = false;
			spy.Look();
			Assert.That(NewSquad(Target.FromActor(spy.Actor)).IsTargetValid, Is.True);
		}

		/// <summary>An enemy spy in a world with the bot that watches it: its sight and disguise can be changed, and Look is the bot's tick.</summary>
		sealed class Watched
		{
			public readonly Actor Actor;
			public readonly Sight Sight = new();
			readonly Disguised disguise = new();
			readonly ModularBot watcher;

			public Watched(BotDisguise02Test test, Player wornAs)
			{
				var playerActor = test.bot.PlayerActor;
				var world = test.world;
				var traits = Activator.CreateInstance(typeof(Actor).Assembly.GetType("OpenRA.TraitDictionary", true), true);
				Set(world, "TraitDict", traits);
				var add = traits.GetType().GetMethod("AddTrait");

				Set(playerActor, "World", world);
				Set(playerActor, "ActorID", 1U);
				watcher = (ModularBot)RuntimeHelpers.GetUninitializedObject(typeof(ModularBot));
				watcher.IsEnabled = true;
				Set(watcher, "world", world);
				Set(watcher, "player", test.bot);
				add.Invoke(traits, new object[] { playerActor, watcher });

				disguise.As = wornAs;
				Actor = NewActor(test.enemy, new ActorInfo("spy"));
				Set(Actor, "World", world);
				Set(Actor, "ActorID", 2U);
				Set(Actor, "EffectiveOwner", disguise);
				Set(Actor, "defaultVisibility", Sight);
				add.Invoke(traits, new object[] { Actor, disguise });
			}

			public void Wear(Player wornAs) => disguise.As = wornAs;

			// absent in a build without the change, where there is nothing to remember
			public void Look() => typeof(ModularBot).GetMethod("NoteDisguisesInSight", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(watcher, null);
		}

		SquadCA NewSquad(Target target)
		{
			var manager = (SquadManagerBotModuleCA)RuntimeHelpers.GetUninitializedObject(typeof(SquadManagerBotModuleCA));
			Set(manager, "Player", bot);
			Set(manager, "Info", new SquadManagerBotModuleCAInfo());

			var squad = (SquadCA)RuntimeHelpers.GetUninitializedObject(typeof(SquadCA));
			Set(squad, "SquadManager", manager);
			squad.Units = new SquadUnits();
			squad.Units.Add(new UnitWposWrapper(NewActor(bot, new ActorInfo("rifle"))));
			typeof(SquadCA).GetProperty("Target", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(squad, target);
			return squad;
		}

		Actor NewEnemy(ActorInfo info, Player disguisedAs)
		{
			var actor = NewActor(enemy, info);
			Set(actor, "EffectiveOwner", new Disguised { As = disguisedAs });
			return actor;
		}

		static Player NewPlayer(string name, string foe)
		{
			var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			player.PlayerMask = new LongBitSet<PlayerBitMask>(name);
			player.AlliedPlayersMask = new LongBitSet<PlayerBitMask>(name);
			player.EnemyPlayersMask = new LongBitSet<PlayerBitMask>(foe);
			return player;
		}

		static Actor NewActor(Player owner, ActorInfo info)
		{
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			Set(actor, "Info", info);
			Set(actor, "Owner", owner);
			Set(actor, "IsInWorld", true);
			Set(actor, "Targetables", new ITargetable[] { new Body() });
			Set(actor, "OccupiesSpace", new Standing());
			Set(actor, "defaultVisibility", new Seen());
			return actor;
		}

		static void Set(object obj, string name, object value)
		{
			for (var type = obj.GetType(); type != null; type = type.BaseType)
			{
				var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
					?? type.GetField($"<{name}>k__BackingField", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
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
