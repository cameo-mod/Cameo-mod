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
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CP95-R1: StealResourceWarhead.DoImpact over two real PlayerResources ledgers. Same minimal-World shell as
	// SuperweaponPlugLimitLifecycleTest (real Actor, Player and trait instances on a reflection-initialised World;
	// only the outer World/OrderManager/Map shells are substituted). Floating text is observed as the queued
	// frame-end task and never drained, so no renderer is needed.
	[TestFixture]
	public class StealResourceWarheadTest
	{
		const string DiskSteal = "DiskSteal";

		static void Set(object obj, string name, object value)
		{
			const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			var field = obj.GetType().GetField(name, flags)
				?? obj.GetType().GetField($"<{name}>k__BackingField", flags);
			field.SetValue(obj, value);
		}

		static void SetProp(object obj, string name, object value) => obj.GetType().GetProperty(name,
			BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(obj, value);

		static T Info<T>(params (string Key, object Value)[] fields) where T : new()
		{
			var info = new T();
			foreach (var (key, value) in fields)
				Set(info, key, value);
			return info;
		}

		static readonly ConstructorInfo ActorCtor = typeof(Actor).GetConstructor(
			BindingFlags.Instance | BindingFlags.NonPublic, null,
			new[] { typeof(World), typeof(string), typeof(TypeDictionary) }, null);

		static readonly MethodInfo ActorInitialize = typeof(Actor).GetMethod("Initialize",
			BindingFlags.Instance | BindingFlags.NonPublic);

		static Actor NewActor(World world, string name, Player owner)
		{
			return (Actor)ActorCtor.Invoke(new object[]
			{
				world, name, new TypeDictionary { new OwnerInit(owner) },
			});
		}

		// Actor.CenterPosition reads OccupiesSpace; the floating text takes the victim's position, so give each
		// test actor a stub that answers WPos.Zero.
		public class StubOccupySpace : DispatchProxy
		{
			protected override object Invoke(MethodInfo method, object[] args) =>
				method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
		}

		sealed class Fixture
		{
			public readonly World World;
			public readonly Queue<Action<World>> FrameEnd = new();
			public readonly Player Thief;
			public readonly Player Victim;
			public readonly Player Neutral;
			public readonly Player Ally;
			public readonly Actor Shooter;
			public readonly Actor Disk;
			public readonly Actor OtherVictimActor;

			public Fixture()
			{
				Log.AddChannel("debug", null);

				World = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
				var traitDictType = typeof(World).Assembly.GetType("OpenRA.TraitDictionary");
				Set(World, "TraitDict", Activator.CreateInstance(traitDictType));
				Set(World, "frameEndActions", FrameEnd);
				Set(World, "SharedRandom", new MersenneTwister(17));

				var orderManager = RuntimeHelpers.GetUninitializedObject(typeof(OrderManager));
				Set(orderManager, "LobbyInfo", new Session());
				Set(World, "OrderManager", orderManager);

				var actors = new Dictionary<string, ActorInfo>
				{
					["playeractor"] = new("playeractor", Info<PlayerResourcesInfo>(("DefaultCash", 0))),
					["shooter"] = new("shooter"),
					["disk"] = new("disk", Info<TargetableInfo>(("TargetTypes", new BitSet<TargetableType>(DiskSteal)))),
					["vehicle"] = new("vehicle", Info<TargetableInfo>(("TargetTypes", new BitSet<TargetableType>("Vehicle")))),
				};

				var rules = new Ruleset(actors, new Dictionary<string, WeaponInfo>(),
					new Dictionary<string, SoundInfo>(), new Dictionary<string, SoundInfo>(),
					new Dictionary<string, MusicInfo>(), new Dictionary<string, PlaylistDefinition>(),
					null, null);
				var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				typeof(Map).GetProperty("Rules").SetValue(map, rules);
				Set(World, "Map", map);

				Thief = NewPlayer("thief");
				Victim = NewPlayer("victim");
				Neutral = NewPlayer("neutral");
				Ally = NewPlayer("ally");

				// Relationships as the engine computes them: the thief is enemy to the victim, ally to Ally, neutral to Neutral.
				Thief.EnemyPlayersMask = Victim.PlayerMask;
				Thief.AlliedPlayersMask = Ally.PlayerMask;

				Shooter = NewInWorld("shooter", Thief);
				Disk = NewInWorld("disk", Victim);
				OtherVictimActor = NewInWorld("vehicle", Victim);
			}

			Player NewPlayer(string name)
			{
				var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
				Set(player, "Playable", true);
				Set(player, "Faction", new FactionInfo());
				Set(player, "InternalName", name);
				Set(player, "World", World);
				player.PlayerMask = new LongBitSet<PlayerBitMask>(name);

				var playerActor = NewActor(World, "playeractor", player);
				Set(player, "PlayerActor", playerActor);
				ActorInitialize.Invoke(playerActor, new object[] { false });
				SetProp(playerActor, "IsInWorld", true);
				playerActor.Trait<PlayerResources>().ResourceCapacity = int.MaxValue;
				return player;
			}

			public Actor NewInWorld(string name, Player owner)
			{
				var actor = NewActor(World, name, owner);
				ActorInitialize.Invoke(actor, new object[] { false });
				Set(actor, "OccupiesSpace", DispatchProxy.Create<IOccupySpace, StubOccupySpace>());
				SetProp(actor, "IsInWorld", true);
				return actor;
			}

			public static PlayerResources Ledger(Player player) => player.PlayerActor.Trait<PlayerResources>();

			public void Fund(Player player, int cash, int resources = 0)
			{
				var ledger = Ledger(player);
				ledger.Cash = cash;
				ledger.Resources = resources;
			}

			public static StealResourceWarhead Warhead(int cash = 200, bool showTicks = true,
				PlayerRelationship relationships = PlayerRelationship.Enemy)
			{
				var warhead = new StealResourceWarhead();
				Set(warhead, "Cash", cash);
				Set(warhead, "ShowTicks", showTicks);
				Set(warhead, "ValidTargets", new BitSet<TargetableType>(DiskSteal));
				Set(warhead, "ValidRelationships", relationships);
				return warhead;
			}

			public void Impact(StealResourceWarhead warhead, Actor victim, Actor source)
			{
				var args = new WarheadArgs { SourceActor = source };
				warhead.DoImpact(Target.FromActor(victim), args);
			}
		}

		[Test]
		public void EnemyDiskIsRobbedOfTheAuthoredAmount()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 1000);
			f.Fund(f.Thief, 50);

			f.Impact(Fixture.Warhead(), f.Disk, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Victim).Cash, Is.EqualTo(800));
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(250));
				Assert.That(f.FrameEnd.Count, Is.EqualTo(1), "one floating text for the real transfer");
			});
		}

		[Test]
		public void AShortAccountIsEmptiedAndTheThiefGetsExactlyThat()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 75);
			f.Fund(f.Thief, 0);

			f.Impact(Fixture.Warhead(), f.Disk, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Victim).Cash, Is.EqualTo(0));
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(75));
			});
		}

		[Test]
		public void HarvestedResourcesCountTowardsTheAvailableSum()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 50, 100);
			f.Fund(f.Thief, 0);

			f.Impact(Fixture.Warhead(), f.Disk, f.Shooter);

			var victim = Fixture.Ledger(f.Victim);
			Assert.Multiple(() =>
			{
				Assert.That(victim.Cash + victim.Resources, Is.EqualTo(0), "the whole 150 is taken, ore first");
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(150));
			});
		}

		[Test]
		public void AnEmptyAccountTransfersNothingAndShowsNoText()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 0);
			f.Fund(f.Thief, 10);

			f.Impact(Fixture.Warhead(), f.Disk, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(10));
				Assert.That(f.FrameEnd.Count, Is.EqualTo(0));
			});
		}

		[Test]
		public void ShowTicksOffQueuesNoText()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 1000);

			f.Impact(Fixture.Warhead(showTicks: false), f.Disk, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(200));
				Assert.That(f.FrameEnd.Count, Is.EqualTo(0));
			});
		}

		[Test]
		public void AllyIsNeverRobbedEvenWhenTheWarheadAllowsEveryRelationship()
		{
			var f = new Fixture();
			var ally = NewAllyTarget(f);
			f.Fund(f.Ally, 1000);
			f.Fund(f.Thief, 0);

			f.Impact(Fixture.Warhead(relationships: PlayerRelationship.Ally | PlayerRelationship.Neutral | PlayerRelationship.Enemy), ally, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Ally).Cash, Is.EqualTo(1000));
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(0));
				Assert.That(f.FrameEnd.Count, Is.EqualTo(0));
			});
		}

		[Test]
		public void NeutralIsNeverRobbedEvenWhenTheWarheadAllowsEveryRelationship()
		{
			var f = new Fixture();
			var neutral = NewNeutralTarget(f);
			f.Fund(f.Neutral, 1000);
			f.Fund(f.Thief, 0);

			f.Impact(Fixture.Warhead(relationships: PlayerRelationship.Ally | PlayerRelationship.Neutral | PlayerRelationship.Enemy), neutral, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Neutral).Cash, Is.EqualTo(1000));
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(0));
			});
		}

		[Test]
		public void OwnActorIsNotATarget()
		{
			var f = new Fixture();
			f.Fund(f.Thief, 500);
			var ownDisk = NewActorFor(f, "disk", f.Thief);

			f.Impact(Fixture.Warhead(), ownDisk, f.Shooter);

			Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(500));
		}

		[Test]
		public void ATargetOfAnInvalidTypeIsIgnored()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 1000);

			f.Impact(Fixture.Warhead(), f.OtherVictimActor, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Victim).Cash, Is.EqualTo(1000));
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(0));
			});
		}

		[Test]
		public void ATargetOutsideTheWorldIsIgnored()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 1000);
			SetProp(f.Disk, "IsInWorld", false);

			f.Impact(Fixture.Warhead(), f.Disk, f.Shooter);

			Assert.That(Fixture.Ledger(f.Victim).Cash, Is.EqualTo(1000));
		}

		[Test]
		public void AMissingSourceActorDoesNotThrowAndTransfersNothing()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 1000);

			Assert.DoesNotThrow(() => f.Impact(Fixture.Warhead(), f.Disk, null));
			Assert.That(Fixture.Ledger(f.Victim).Cash, Is.EqualTo(1000));
		}

		[Test]
		public void ANegativeAuthoredAmountTransfersNothing()
		{
			var f = new Fixture();
			f.Fund(f.Victim, 1000);

			f.Impact(Fixture.Warhead(cash: -50), f.Disk, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Victim).Cash, Is.EqualTo(1000));
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(0));
			});
		}

		[Test]
		public void ARecipientNearTheCapKeepsTheEngineSaturationAndTheVictimIsStillDebited()
		{
			// GiveCash saturates at Int32.MaxValue (engine behaviour, unchanged): part of the credit may be lost,
			// the debit is exact and nothing wraps negative.
			var f = new Fixture();
			f.Fund(f.Victim, 1000);
			f.Fund(f.Thief, int.MaxValue - 50);

			f.Impact(Fixture.Warhead(), f.Disk, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Victim).Cash, Is.EqualTo(800));
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(int.MaxValue));
			});
		}

		[Test]
		public void AVictimWhoseSumExceedsInt32IsRejectedByTheDebitAndTheThiefGetsNothing()
		{
			// Cash + Resources wraps in PlayerResources.GetCashAndResources (int), so TakeCash refuses the debit.
			// The warhead must not credit anything then (the old code credited the thief regardless).
			var f = new Fixture();
			f.Fund(f.Victim, int.MaxValue, int.MaxValue);
			f.Fund(f.Thief, 0);

			f.Impact(Fixture.Warhead(), f.Disk, f.Shooter);

			Assert.Multiple(() =>
			{
				Assert.That(Fixture.Ledger(f.Thief).Cash, Is.EqualTo(0), "no credit without a successful debit");
				Assert.That(Fixture.Ledger(f.Victim).Cash, Is.EqualTo(int.MaxValue));
				Assert.That(Fixture.Ledger(f.Victim).Resources, Is.EqualTo(int.MaxValue));
				Assert.That(f.FrameEnd.Count, Is.EqualTo(0), "no floating text without a transfer");
			});
		}

		[Test]
		public void TheYuriStealWarheadIsEnemyOnlyInRules()
		{
			var path = System.IO.Path.Combine(System.AppContext.BaseDirectory, "source", "mods/cameo/ContentPacks/RedAlert2/Yuri/yaml/weapons.yaml");
			Assert.That(System.IO.File.Exists(path), Is.True, "the Yuri weapons.yaml is linked into the test output by the csproj");

			var text = System.IO.File.ReadAllText(path).Replace("\r\n", "\n");
			var at = text.IndexOf("Warhead@Steal: StealResource", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0));
			var block = text.Substring(at, text.IndexOf("Warhead@2Dam", at, StringComparison.Ordinal) - at);
			Assert.That(block, Does.Contain("ValidRelationships: Enemy\n").And.Not.Contain("Neutral"));
		}

		static Actor NewActorFor(Fixture f, string name, Player owner) => f.NewInWorld(name, owner);

		static Actor NewAllyTarget(Fixture f) => NewActorFor(f, "disk", f.Ally);

		static Actor NewNeutralTarget(Fixture f) => NewActorFor(f, "disk", f.Neutral);
	}
}
