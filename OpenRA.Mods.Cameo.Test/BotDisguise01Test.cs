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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-DISGUISE-01: a computer player's squads take a unit for an enemy by the rule AutoTarget uses, so a disguise fools them
	// as it fools a player's units, and a unit that ignores disguises still sees through it.
	[TestFixture]
	public class BotDisguise01Test
	{
		sealed class Disguised : IEffectiveOwner
		{
			public Player As;
			bool IEffectiveOwner.Disguised => As != null;
			Player IEffectiveOwner.Owner => As;
		}

		sealed class Seen : IDefaultVisibility
		{
			bool IDefaultVisibility.IsVisible(Actor self, Player byPlayer) => true;
		}

		sealed class Body : ITargetable
		{
			BitSet<TargetableType> ITargetable.TargetTypes => new("Ground");
			bool ITargetable.TargetableBy(Actor self, Actor byActor) => true;
			bool ITargetable.RequiresForceFire => false;
		}

		Player bot, enemy;
		SquadManagerBotModuleCA manager;

		[SetUp]
		public void SetUp()
		{
			bot = NewPlayer("bot", "foe");
			enemy = NewPlayer("foe", "bot");
			Set(bot, "PlayerActor", NewActor(bot, new ActorInfo("player")));

			manager = (SquadManagerBotModuleCA)RuntimeHelpers.GetUninitializedObject(typeof(SquadManagerBotModuleCA));
			Set(manager, "Player", bot);
			Set(manager, "Info", new SquadManagerBotModuleCAInfo());
		}

		[Test]
		public void ADisguisedEnemyIsNotATarget()
		{
			Assert.That(manager.IsPreferredEnemyUnit(NewEnemy(bot)), Is.False);
		}

		[Test]
		public void TheSameUnitWithoutItsDisguiseIsATarget()
		{
			Assert.That(manager.IsPreferredEnemyUnit(NewEnemy(null)), Is.True);
		}

		[Test]
		public void ADogSeesThroughWhileTheRestStayFooled()
		{
			var perUnit = typeof(SquadManagerBotModuleCA).GetMethod("DisguiseFools", BindingFlags.Static | BindingFlags.Public);
			Assert.That(perUnit, Is.Not.Null, "disguises are not judged per unit");

			var spy = NewEnemy(bot);
			Assert.That((bool)perUnit.Invoke(null, new object[] { spy, NewDog() }), Is.False);
			Assert.That((bool)perUnit.Invoke(null, new object[] { spy, NewRifle() }), Is.True);

			// some of the checks ask before they have looked for an owner
			Assert.That((bool)perUnit.Invoke(null, new object[] { NewActor(null, new ActorInfo("nobody's")), NewRifle() }), Is.False);
		}

		[Test]
		public void ASquadDoesNotKeepADisguisedTargetEvenBehindADog()
		{
			Assert.That(NewSquad(NewRifle(), Target.FromActor(NewEnemy(bot))).IsTargetValid, Is.False);
			Assert.That(NewSquad(NewDog(), Target.FromActor(NewEnemy(bot))).IsTargetValid, Is.False);
			Assert.That(NewSquad(NewRifle(), Target.FromActor(NewEnemy(null))).IsTargetValid, Is.True);
		}

		[Test]
		public void ANeutralWreckThatStillShowsAnEnemyIsNoTarget()
		{
			var wreck = NewActor(NewPlayer("neutral", "nobody"), new ActorInfo("wreck"));
			Set(wreck, "EffectiveOwner", new Disguised { As = enemy });
			Assert.That(manager.IsPreferredEnemyUnit(wreck), Is.False);
		}

		[Test]
		public void ARememberedEnemyKeepsTheOwnerItWasLastSeenWith()
		{
			// The live unit has put a disguise on since the bot last saw it: the memory is what counts.
			var frozen = (FrozenActor)RuntimeHelpers.GetUninitializedObject(typeof(FrozenActor));
			Set(frozen, "actor", NewEnemy(bot));
			Set(frozen, "Owner", enemy);
			Set(frozen, "Visible", true);

			Assert.That(NewSquad(NewRifle(), Target.FromFrozenActor(frozen)).IsTargetValid, Is.True);
			Assert.That(frozen.Owner, Is.SameAs(enemy));
		}

		Actor NewEnemy(Player disguisedAs)
		{
			var actor = NewActor(enemy, new ActorInfo("spy"));
			Set(actor, "EffectiveOwner", new Disguised { As = disguisedAs });
			return actor;
		}

		Actor NewRifle() => NewActor(bot, new ActorInfo("rifle"));

		Actor NewDog()
		{
			var type = typeof(ActorExts).Assembly.GetType("OpenRA.Mods.Common.Traits.IgnoresDisguiseInfo", true);
			return NewActor(bot, new ActorInfo("dog", (TraitInfo)Activator.CreateInstance(type, true)));
		}

		SquadCA NewSquad(Actor leader, Target target)
		{
			var squad = (SquadCA)RuntimeHelpers.GetUninitializedObject(typeof(SquadCA));
			Set(squad, "SquadManager", manager);
			squad.Units = new SquadUnits();
			squad.Units.Add(new UnitWposWrapper(leader));
			typeof(SquadCA).GetProperty("Target", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(squad, target);
			return squad;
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
