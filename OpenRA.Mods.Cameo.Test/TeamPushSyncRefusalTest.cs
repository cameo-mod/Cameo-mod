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
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TEAM-PUSH-SYNC-01: the call and the shared start order only units leased to the squad manager. Runs the real call, take, start, lease heartbeat, membership door and squad states on
	// shells of the world and the player (the harness of ConcaveDeadMemberRuntimeTest); only the lease service and the bot's order queue are doubles.
	[TestFixture]
	public sealed class TeamPushSyncRefusalTest
	{
		const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		static FieldInfo Field(object obj, string name)
		{
			for (var type = obj.GetType(); type != null; type = type.BaseType)
				if ((type.GetField(name, Any) ?? type.GetField($"<{name}>k__BackingField", Any)) is { } field)
					return field;

			throw new MissingFieldException($"{obj.GetType().Name}.{name}");
		}

		static void Set(object obj, string name, object value) => Field(obj, name).SetValue(obj, value);

		// A new, empty collection of the field's own type.
		static void SetNew(object obj, params string[] names)
		{
			foreach (var name in names)
				Set(obj, name, Activator.CreateInstance(Field(obj, name).FieldType));
		}

		static T Shell<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

		static T Info<T>(params (string Key, object Value)[] fields) where T : new()
		{
			var info = new T();
			foreach (var (key, value) in fields)
				Set(info, key, value);

			return info;
		}

		// Refused: nobody holds the unit when it is asked for, and the claim is refused all the same.
		sealed class RefusingLeases : IBotUnitLeases
		{
			public readonly HashSet<Actor> Refused = new();
			readonly Dictionary<Actor, BotLease> held = new();

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks)
			{
				if (Refused.Contains(actor) || IsClaimedByOther(actor, owner))
					return false;

				held[actor] = new BotLease(owner, purpose, 0, durationTicks);
				return true;
			}

			public void Release(Actor actor, string owner)
			{
				if (!IsClaimedByOther(actor, owner))
					held.Remove(actor);
			}

			public bool IsClaimedByOther(Actor actor, string owner) => held.TryGetValue(actor, out var lease) && lease.Owner != owner;
			public BotLease? LeaseOf(Actor actor) => held.TryGetValue(actor, out var lease) ? lease : null;
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => false;
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => false;
		}

		sealed class RefusingLeasesInfo : TraitInfo
		{
			public readonly RefusingLeases Leases = new();
			public override object Create(ActorInitializer init) => Leases;
		}

		sealed class RecordingBot : IBot
		{
			// Every ordered unit, with the owner of its lease at the moment of the order.
			public readonly List<(string Order, uint Unit, string LeaseOwner)> Orders = new();
			readonly IBotUnitLeases leases;

			public RecordingBot(Player player, IBotUnitLeases leases)
			{
				Player = player;
				this.leases = leases;
			}

			public Player Player { get; }
			public IBotInfo Info => null;
			public void Activate(Player p) { }
			public void QueueOrder(Order order)
			{
				foreach (var unit in order.GroupedActors ?? new[] { order.Subject })
					Orders.Add((order.OrderString, unit.ActorID, leases.LeaseOf(unit)?.Owner));
			}
		}

		sealed class Fixture
		{
			static readonly ConstructorInfo ActorCtor = typeof(Actor).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
				new[] { typeof(World), typeof(string), typeof(TypeDictionary) }, null);

			public readonly RefusingLeases Leases;
			public readonly RecordingBot Bot;
			public readonly SquadManagerBotModuleCA Manager = Shell<SquadManagerBotModuleCA>();
			static readonly WPos Rally = new(20480, 20480, 0);
			readonly TeamLeadOrder order = new(1, "seat", Rally, new WPos(40960, 40960, 0), 0, 0);
			readonly World world = Shell<World>();
			readonly Player player = Shell<Player>();

			// door: the armed membership door (every personality has it on). Off = only the lease heartbeat hands a refused unit off.
			public Fixture(bool door)
			{
				Log.AddChannel("debug", null);
				Set(world, "TraitDict", Activator.CreateInstance(typeof(World).Assembly.GetType("OpenRA.TraitDictionary")));
				Set(world, "SharedRandom", new MersenneTwister(17));
				var orderManager = Shell<OrderManager>();
				Set(orderManager, "LobbyInfo", new Session());
				Set(world, "OrderManager", orderManager);

				var leasesInfo = new RefusingLeasesInfo();
				Leases = leasesInfo.Leases;
				var weapon = Info<WeaponInfo>(("Range", new WDist(4096)), ("Warheads", ImmutableArray.Create<IWarhead>(Info<TargetDamageWarhead>(("Damage", 100)))));
				var actors = new Dictionary<string, ActorInfo>
				{
					["member"] = new("member", Info<MobileInfo>(("Locomotor", "walk"), ("Speed", 100)), Info<AttackOmniInfo>(), Info<ArmamentInfo>(("Weapon", "mgun"))),
					["playeractor"] = new("playeractor", leasesInfo),
					["world"] = new("world", Info<LocomotorInfo>(("Name", "walk"))),
				};
				var rules = new Ruleset(actors, new Dictionary<string, WeaponInfo> { ["mgun"] = weapon }, new Dictionary<string, SoundInfo>(),
					new Dictionary<string, SoundInfo>(), new Dictionary<string, MusicInfo>(), new Dictionary<string, PlaylistDefinition>(), null, null);

				var map = Shell<Map>();
				Set(map, "Rules", rules);
				Set(map, "Grid", new MapGrid(new MiniYaml("")));
				Set(map, "Ramp", new CellLayer<byte>(MapGridType.Rectangular, new Size(64, 64)));
				Set(world, "Map", map);

				Set(player, "Playable", true);
				Set(player, "IsBot", true);
				Set(player, "Faction", new FactionInfo());
				Set(player, "InternalName", "own");
				Set(player, "World", world);
				Set(world, "Players", new[] { player });
				Set(player, "PlayerActor", NewActor("playeractor"));
				Bot = new RecordingBot(player, Leases);

				Set(Manager, "World", world);
				Set(Manager, "Player", player);
				Set(Manager, "Info", Info<SquadManagerBotModuleCAInfo>(("SquadLeaseMembership", door), ("SquadDoorRefusedRemoves", door)));
				Set(Manager, "bot", Bot);
				Set(Manager, "teamLeadKey", "seat");
				Set(Manager, "unitCannotBeOrdered", (Predicate<Actor>)(a =>
					a == null || a.Owner != player || a.IsDead || !a.IsInWorld || a.CurrentActivity is Enter));
				Set(Manager, "notifyIdleBaseUnits", Array.Empty<IBotNotifyIdleBaseUnits>());
				Set(Manager, "Squads", new SquadRoster<SquadCA>(s => s.Units.Record(), s => s.Units.Forget()));
				SetNew(Manager, "unitsHangingAroundTheBase", "activeUnits", "claimedBySquads", "heldBySquadsScratch", "squadUnitsScratch", "squadMissions", "fireUnits",
					"drainingUnits", "cachedUnitValues", "teamPushSyncOffered", "teamPushSyncPlans", "teamPushSyncAbsent", "Members");
#if CAMEO_DEV_LOGGING
				// M9.03 G3: the DEV wave credit notes the members at the rally in a fixed array. A shell object runs no field initializer, so the fixture makes it like the class does.
				Set(Manager, "waveRead", Array.CreateInstance(Field(Manager, "waveRead").FieldType.GetElementType(), WaveBarValueAware.MaxFloor));
#endif
				if (door)
					ArmDoor();
			}

			// The wiring of the manager's constructor, with its own private methods.
			void ArmDoor()
			{
				T Bind<T>(string method) where T : Delegate
				{
					var info = typeof(SquadManagerBotModuleCA).GetMethod(method, Any | BindingFlags.Static);
					return (T)Delegate.CreateDelegate(typeof(T), info.IsStatic ? null : Manager, info);
				}

				var adapter = new SquadLeaseAdapter<Actor, IBotUnitLeases>((HashSet<Actor>)Field(Manager, "claimedBySquads").GetValue(Manager), Bind<Func<IBotUnitLeases>>("SquadDoorRegistry"),
					Bind<Func<IBotUnitLeases, Actor, bool>>("SquadDoorClaim"), Bind<Action<IBotUnitLeases, Actor>>("SquadDoorRelease"), Bind<Func<IBotUnitLeases, Actor, bool>>("SquadDoorBegin"),
					Bind<Func<bool>>("SquadDoorRemovesRefused"), Bind<Func<Actor, bool>>("SquadDrainKeeps"));
				Set(Manager, "squadLeaseAdapter", adapter);
				Set(Manager, "squadLeaseDoor", adapter.Door);
				Manager.Members.EnteredIn = adapter.Entered;
				Manager.Members.Left = adapter.Left;
				Manager.Members.RefusedRemoved = Bind<Action<Actor>>("RemovedByRefusal");
			}

			Actor NewActor(string name) => (Actor)ActorCtor.Invoke(new object[] { world, name, new TypeDictionary { new OwnerInit(player) } });

			Actor Member(bool inWorld)
			{
				var unit = NewActor("member");
				Set(unit, "IsInWorld", inWorld);
				Set(unit.OccupiesSpace, "CenterPosition", Rally);
				return unit;
			}

			public Actor PoolUnit(bool inWorld = true)
			{
				var unit = Member(inWorld);
				((List<UnitWposWrapper>)Field(Manager, "unitsHangingAroundTheBase").GetValue(Manager)).Add(new UnitWposWrapper(unit));
				((List<Actor>)Field(Manager, "activeUnits").GetValue(Manager)).Add(unit);
				return unit;
			}

			public Actor[] GatheringSquad(int count)
			{
				var units = Enumerable.Range(0, count).Select(_ => Member(true)).ToArray();
				var squad = new SquadCA(Bot, Manager, SquadCAType.Rush);
				Set(squad.FuzzyStateMachine, "currentState", new TeamLeadGatherStateCA(order));
				Manager.Squads.Add(squad);
				foreach (var unit in units)
				{
					squad.Units.Add(new UnitWposWrapper(unit));
					Leases.TryClaim(unit, nameof(SquadManagerBotModuleCA), BotLeasePurpose.Squad, 200);
				}

				return units;
			}

			public bool Active(Actor unit) => ((List<Actor>)Field(Manager, "activeUnits").GetValue(Manager)).Contains(unit);
			void Run(string method, params object[] args) => typeof(SquadManagerBotModuleCA).GetMethod(method, Any).Invoke(Manager, args);
			public void Call() => Run("TeamPushSyncCall", order);

			// The start tick of the prepared squads, with their target already resolved.
			public void Start()
			{
				var plans = (System.Collections.IList)Field(Manager, "teamPushSyncPlans").GetValue(Manager);
				foreach (var squad in Manager.Squads)
				{
					var plan = Activator.CreateInstance(plans.GetType().GetGenericArguments()[0]);
					Set(plan, "Squad", squad);
					Set(plan, "Resolved", true);
					plans.Add(plan);
				}

				Run("TeamPushSyncStart", order, 0);
			}
		}

		const string Ours = nameof(SquadManagerBotModuleCA);

		[Test]
		public void ARefusedUnitIsNotOrdered([Values] bool formed, [Values] bool door)
		{
			var f = new Fixture(door);
			var expected = new List<uint>();
			if (!formed)
				expected.Add(f.GatheringSquad(1)[0].ActorID);

			var refused = f.PoolUnit();
			var leased = f.PoolUnit();
			f.PoolUnit(inWorld: false);
			expected.Add(leased.ActorID);
			f.Leases.Refused.Add(refused);

			f.Call();

			Assert.That(f.Bot.Orders, Is.EqualTo(new[] { ("Move", leased.ActorID, Ours) }), "the leased unit walks to the rally; the refused one and the one out of the world get nothing");
			Assert.That(f.Manager.Squads.Count, Is.EqualTo(1));
			Assert.That(f.Manager.Squads[0].Units.Select(u => u.Actor.ActorID), Is.EqualTo(expected));
			Assert.That(f.Active(refused), Is.False, "handed off, so it is taken back once it is free");
			Assert.That(f.Active(leased), Is.True);
			if (door)
				Assert.That(f.Manager.squadLeaseDoor.Refused, Is.EqualTo(1), "the door refused it, not the heartbeat");
		}

		[Test]
		public void ANewSquadWithoutALeasedUnitIsDropped([Values] bool door)
		{
			var f = new Fixture(door);
			f.Leases.Refused.Add(f.PoolUnit());
			f.Leases.Refused.Add(f.PoolUnit());

			f.Call();

			Assert.That(f.Bot.Orders, Is.Empty);
			Assert.That(f.Manager.Squads.Count, Is.Zero);
			Assert.That(f.Manager.OffensiveSquadsLaunched, Is.Zero, "it never counted as a launch");
		}

		[Test]
		public void TheStartOrdersOnlyUnitsItHoldsTheLeaseOf([Values] bool door)
		{
			var f = new Fixture(door);
			var units = f.GatheringSquad(4);
			var (kept, expired, lost, foreign) = (units[0], units[1], units[2], units[3]);
			foreach (var unit in new[] { expired, lost, foreign })
				f.Leases.Release(unit, Ours);

			f.Leases.Refused.Add(lost);
			f.Leases.TryClaim(foreign, "OtherModule", BotLeasePurpose.Squad, 200);

			f.Start();

			Assert.That(f.Bot.Orders, Is.EqualTo(new[] { ("AttackMove", kept.ActorID, Ours), ("AttackMove", expired.ActorID, Ours) }),
				"an expired lease is claimed again before the order; a unit that cannot be claimed is not ordered");
			Assert.That(f.Manager.Squads[0].Units.Select(u => u.Actor.ActorID), Is.EqualTo(new[] { kept.ActorID, expired.ActorID }));
			Assert.That(f.Leases.LeaseOf(foreign)?.Owner, Is.EqualTo("OtherModule"));
		}
	}
}
