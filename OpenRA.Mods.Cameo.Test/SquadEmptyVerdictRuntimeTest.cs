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
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.CA;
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
	// MISSION-LIFECYCLE-01 (b) and (c), at runtime: a squad emptied by a death is a Failed with its death count; a squad emptied
	// by a transfer, a loan, a mind-control or a kick is Released with no learning verdict; one attempt reaches the sinks once.
	// The real CleanSquads and ReportMissionAttempt run on a real SquadManagerBotModuleCA and SquadCA. The world, the player and
	// the actors are shells built the way ConcaveDeadMemberRuntimeTest builds them, with the same reflection route.
	[TestFixture]
	public class SquadEmptyVerdictRuntimeTest
	{
		static void Set(object obj, string name, object value)
		{
			const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			var type = obj.GetType();
			while (type != null)
			{
				var field = type.GetField(name, flags) ?? type.GetField($"<{name}>k__BackingField", flags);
				if (field != null)
				{
					field.SetValue(obj, value);
					return;
				}

				type = type.BaseType;
			}

			throw new MissingFieldException($"{obj.GetType().Name}.{name}");
		}

		static object Get(object obj, string name)
		{
			const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			var type = obj.GetType();
			while (type != null)
			{
				var field = type.GetField(name, flags) ?? type.GetField($"<{name}>k__BackingField", flags);
				if (field != null)
					return field.GetValue(obj);

				type = type.BaseType;
			}

			throw new MissingFieldException($"{obj.GetType().Name}.{name}");
		}

		static void SetProp(object obj, string name, object value) => obj.GetType().GetProperty(name,
			BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(obj, value);

		// Actor ctor is internal to OpenRA.Game; same reflection route as ConcaveDeadMemberRuntimeTest.
		static readonly ConstructorInfo ActorCtor = typeof(Actor).GetConstructor(
			BindingFlags.Instance | BindingFlags.NonPublic, null,
			new[] { typeof(World), typeof(string), typeof(TypeDictionary) }, null);

		static Actor NewActor(World world, string name, Player owner)
		{
			return (Actor)ActorCtor.Invoke(new object[]
			{
				world, name, new TypeDictionary { new OwnerInit(owner) },
			});
		}

		// Not sealed and not private: DispatchProxy.Create subclasses it at runtime (ConcaveDeadMemberRuntimeTest does the same).
		public class SpatialIndex : DispatchProxy
		{
			protected override object Invoke(MethodInfo method, object[] args) => method.Name == "ActorsInBox"
				? new List<Actor>() : throw new NotSupportedException(method.Name);
		}

		sealed class RecordingSink : IBotMissionOutcomeSink
		{
			public readonly List<(string Mission, int Attempt, BotMissionAttemptState State, string Reason)> Reports = new();

			public void Report(string missionId, int attemptId, BotMissionAttemptState state, string reason, int tick) =>
				Reports.Add((missionId, attemptId, state, reason));
		}

		sealed class Fixture
		{
			public readonly World World;
			public readonly Player Player;
			public readonly Player Other;
			public readonly SquadManagerBotModuleCA Manager;
			public readonly RecordingSink Sink = new();
			public readonly BotMission Mission = new() { Type = BotMissionType.Raid, RegionIndex = 1, MissionId = "raid:self:r1" };
			readonly Type missionAttemptType;

			public Fixture()
			{
				World = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
				var traitDictType = typeof(World).Assembly.GetType("OpenRA.TraitDictionary");
				Set(World, "TraitDict", Activator.CreateInstance(traitDictType));
				Set(World, "frameEndActions", new Queue<Action<World>>());

				// The member has no traits, so its only state is what the verdict reads: owner, death, world membership and
				// transport. The passenger carries Passenger, the one trait the loaded check reads. The player actor carries the
				// per-player tracker, which the ledger and the sink dedupe read.
				var actors = new Dictionary<string, ActorInfo>
				{
					["member"] = new ActorInfo("member"),
					["passenger"] = new ActorInfo("passenger", new PassengerInfo()),
					["world"] = new ActorInfo("world"),
					["player"] = new ActorInfo("player", new BotMissionAttemptTrackerInfo()),
				};
				var rules = new Ruleset(actors, new Dictionary<string, WeaponInfo>(), new Dictionary<string, SoundInfo>(),
					new Dictionary<string, SoundInfo>(), new Dictionary<string, MusicInfo>(),
					new Dictionary<string, PlaylistDefinition>(), null, null);
				var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				typeof(Map).GetProperty("Rules").SetValue(map, rules);
				Set(World, "Map", map);
				Set(World, "ActorMap", DispatchProxy.Create<IActorMap, SpatialIndex>());

				Player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
				Set(Player, "Playable", true);
				Set(Player, "IsBot", true);
				Set(Player, "InternalName", "own");
				Set(Player, "World", World);
				Set(World, "Players", new[] { Player });

				Other = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
				Set(Other, "InternalName", "other");
				Set(Other, "World", World);

				// The player actor holds the tracker; the world actor is the log hub's home (no hub is attached here).
				Set(Player, "PlayerActor", NewActor(World, "player", Player));
				Set(World, "WorldActor", NewActor(World, "world", Player));

				Manager = (SquadManagerBotModuleCA)RuntimeHelpers.GetUninitializedObject(typeof(SquadManagerBotModuleCA));
				Set(Manager, "World", World);
				Set(Manager, "Player", Player);
				Set(Manager, "unitCannotBeOrdered", (Predicate<Actor>)(a =>
					a == null || a.Owner != Player || a.IsDead || !a.IsInWorld || a.CurrentActivity is Enter));
				Set(Manager, "Squads", new List<SquadCA>());
				Set(Manager, "missionOutcomeSinks", new IBotMissionOutcomeSink[] { Sink });
				missionAttemptType = typeof(SquadManagerBotModuleCA).GetNestedType("MissionAttempt", BindingFlags.NonPublic);
				Set(Manager, "squadMissions", Activator.CreateInstance(
					typeof(Dictionary<,>).MakeGenericType(typeof(SquadCA), missionAttemptType)));
			}

			public SquadCA NewSquad()
			{
				var squad = (SquadCA)RuntimeHelpers.GetUninitializedObject(typeof(SquadCA));
				Set(squad, "Units", new List<UnitWposWrapper>());
				Set(squad, "NewUnits", new HashSet<Actor>());
				Set(squad, "WaitingUnits", new HashSet<Actor>());
				Set(squad, "RearmingUnits", new HashSet<Actor>());
				Set(squad, "Type", SquadCAType.Guerrilla);
				Manager.Squads.Add(squad);
				return squad;
			}

			// The open attempt of a squad, as the manager holds it after the squad committed.
			public void OpenAttempt(SquadCA squad, int number = 1)
			{
				var attempt = Activator.CreateInstance(missionAttemptType, true);
				Set(attempt, "Mission", Mission);
				Set(attempt, "Number", number);
				((IDictionary)Get(Manager, "squadMissions"))[squad] = attempt;
			}

			public Actor AddAlive(SquadCA squad)
			{
				var a = NewActor(World, "member", Player);
				SetProp(a, "IsInWorld", true);
				squad.Units.Add(new UnitWposWrapper(a));
				return a;
			}

			// A member that died: the death is the only thing that makes the squad a loss.
			public Actor AddDead(SquadCA squad, Player owner = null)
			{
				var a = NewActor(World, "member", owner ?? Player);
				SetProp(a, "Disposed", true);
				squad.Units.Add(new UnitWposWrapper(a));
				return a;
			}

			// A member loaded into a transport: out of the world, alive, and its Passenger names the transport.
			public Actor AddPassenger(SquadCA squad, Actor transport)
			{
				var a = NewActor(World, "passenger", Player);
				SetProp(a, "IsInWorld", false);
				a.TraitOrDefault<Passenger>().Transport = transport;
				squad.Units.Add(new UnitWposWrapper(a));
				return a;
			}

			public void CleanSquads() => Invoke("CleanSquads");

			public object Invoke(string name, params object[] args) =>
				typeof(SquadManagerBotModuleCA).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Manager, args);
		}

		[Test]
		public void ADeathEmptiedSquadBooksFailedWithTheDeathCount()
		{
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			f.AddDead(squad);
			f.AddDead(squad);

			// The first pass prunes the two dead members; the squad is still listed, so it is booked on the next pass.
			f.CleanSquads();
			Assert.That(Get(squad, "MembersLost"), Is.EqualTo(2));
			Assert.That(f.Sink.Reports, Is.Empty);

			f.CleanSquads();
			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].Mission, Is.EqualTo("raid:self:r1"));
			Assert.That(f.Sink.Reports[0].Attempt, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Failed));
			Assert.That(f.Sink.Reports[0].Reason, Is.EqualTo(BotMissionReasons.LostUnits));
			Assert.That(f.Manager.Squads, Is.Empty);
		}

		[Test]
		public void ASquadEmptiedByATransferIsReleasedAndNeverFailed()
		{
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			f.AddAlive(squad);

			// The removal a transfer makes: the member is sent elsewhere alive, and nothing died.
			squad.Units.Clear();
			f.CleanSquads();

			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Released));
			Assert.That(f.Sink.Reports[0].Reason, Is.EqualTo(BotMissionReasons.Reserved));
			Assert.That(Get(squad, "MembersLost"), Is.EqualTo(0));
		}

		[Test]
		public void AMemberThatChangedOwnerIsNotALoss()
		{
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);

			// Mind-control or a capture: the member is dead for the squad, but it belongs to another owner now.
			f.AddDead(squad, f.Other);
			f.CleanSquads();
			f.CleanSquads();

			Assert.That(Get(squad, "MembersLost"), Is.EqualTo(0));
			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Released));
			Assert.That(f.Sink.Reports[0].Reason, Is.EqualTo(BotMissionReasons.Reserved));
		}

		[Test]
		public void ALoadedPassengerIsNotALoss()
		{
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			var transport = NewActor(f.World, "member", f.Player);
			f.AddPassenger(squad, transport);

			// Out of the world, but loaded: the squad is emptied by the prune with no death counted.
			f.CleanSquads();
			f.CleanSquads();

			Assert.That(Get(squad, "MembersLost"), Is.EqualTo(0));
			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Released));
		}

		[Test]
		public void DeathsAcrossTicksAccumulateAndTheSquadIsBookedOnce()
		{
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			f.AddDead(squad);
			var second = f.AddAlive(squad);

			f.CleanSquads();
			Assert.That(Get(squad, "MembersLost"), Is.EqualTo(1));
			Assert.That(f.Sink.Reports, Is.Empty, "the squad still has a member");

			SetProp(second, "Disposed", true);
			f.CleanSquads();
			Assert.That(Get(squad, "MembersLost"), Is.EqualTo(2));
			Assert.That(f.Sink.Reports, Is.Empty, "emptied this pass, booked on the next");

			f.CleanSquads();
			f.CleanSquads();
			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1), "one terminal, however many passes follow");
			Assert.That(f.Sink.Reports[0].Reason, Is.EqualTo(BotMissionReasons.LostUnits));
		}

		[Test]
		public void ThePruneCountsADeathWhetherItRunsInCleanSquadsOrOnTheAttackVisit()
		{
			var f = new Fixture();
			var squad = f.NewSquad();
			f.AddDead(squad);
			f.AddAlive(squad);

			f.Invoke("PruneSquadMembers", squad);

			Assert.That(Get(squad, "MembersLost"), Is.EqualTo(1));
			Assert.That(squad.Units.Count, Is.EqualTo(1));
		}

		[Test]
		public void EmptiedSquadVerdictIsALossOnlyWithADeath()
		{
			Assert.That(SquadManagerBotModuleCA.EmptiedSquadVerdict(0),
				Is.EqualTo((BotMissionAttemptState.Released, BotMissionReasons.Reserved)));
			Assert.That(SquadManagerBotModuleCA.EmptiedSquadVerdict(3),
				Is.EqualTo((BotMissionAttemptState.Failed, BotMissionReasons.LostUnits)));
		}

		[Test]
		public void AMixedDeathAndTransferEmptiesAsALossWithTheDeathCount()
		{
			// One member dies and another is transferred out in the same pass: the death makes the emptied squad a loss,
			// and the count is the deaths only, so the transferred member is not counted.
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			f.AddDead(squad);
			f.AddAlive(squad);
			squad.Units.RemoveAll(u => u.Actor != null && !u.Actor.IsDead);

			f.CleanSquads();
			f.CleanSquads();

			Assert.That(Get(squad, "MembersLost"), Is.EqualTo(1));
			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Failed));
			Assert.That(f.Sink.Reports[0].Reason, Is.EqualTo(BotMissionReasons.LostUnits));
		}

		// The per-site tests. Each mirrors the removal its site makes on a squad's member list and then runs the real
		// CleanSquads, so the site's consequence is checked at the one place a squad is booked.

		[Test]
		public void SiteHarassCapMergeBooksOnlySupersededAndNeverFailed()
		{
			// HarassCap merges a small raid into a target: it books Superseded first, then clears the source.
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			f.AddAlive(squad);
			f.AddAlive(squad);

			f.Invoke("ResolveMissionAttempt", squad, BotMissionAttemptState.Released, BotMissionReasons.Superseded, (int?)null);
			squad.Units.Clear();
			f.CleanSquads();

			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Released));
			Assert.That(f.Sink.Reports[0].Reason, Is.EqualTo(BotMissionReasons.Superseded));
		}

		[Test]
		public void SiteGuardLendEmptiesAsATransferNotAFailure()
		{
			// ArmyGuardLendTo lends the guard's spare members to the pool; with every member lent, the guard is emptied.
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			var lent = f.AddAlive(squad);
			squad.Units.RemoveAll(u => u.Actor == lent);
			f.CleanSquads();

			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Released));
			Assert.That(f.Sink.Reports[0].Reason, Is.EqualTo(BotMissionReasons.Reserved));
		}

		[Test]
		public void SitePipeline02DefendPickEmptiesAsATransferNotAFailure()
		{
			// Pipeline02 takes a rush squad's last member to defend the base: the member joins the defence, alive.
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			var picked = f.AddAlive(squad);
			squad.Units.RemoveAll(u => u.Actor == picked);
			f.CleanSquads();

			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1));
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Released));
			Assert.That(f.Sink.Reports[0].Reason, Is.EqualTo(BotMissionReasons.Reserved));
		}

		[Test]
		public void SiteAggTeamPartialDetachKeepsTheSquadAndBooksNothing()
		{
			// AggTeam releases only the planned units; the squad keeps the rest, so it is never emptied and never booked.
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			var kept = f.AddAlive(squad);
			var released = f.AddAlive(squad);
			squad.Units.RemoveAll(u => u.Actor == released);
			f.CleanSquads();
			f.CleanSquads();

			Assert.That(f.Manager.Squads.Contains(squad), Is.True);
			Assert.That(squad.Units.Single().Actor, Is.SameAs(kept));
			Assert.That(f.Sink.Reports, Is.Empty);
		}

		[Test]
		public void SitePincerPushSplitKeepsAParentMemberAndBooksNothing()
		{
			// PincerPush never takes the parent's last member (it returns when fewer than one would remain).
			var f = new Fixture();
			var squad = f.NewSquad();
			f.OpenAttempt(squad);
			var parentMember = f.AddAlive(squad);
			var split = f.AddAlive(squad);
			squad.Units.RemoveAll(u => u.Actor == split);
			f.CleanSquads();
			f.CleanSquads();

			Assert.That(f.Manager.Squads.Contains(squad), Is.True);
			Assert.That(squad.Units.Single().Actor, Is.SameAs(parentMember));
			Assert.That(f.Sink.Reports, Is.Empty);
		}

		[Test]
		public void ASecondTerminalForOneAttemptReachesTheSinksOnce()
		{
			var f = new Fixture();
			f.Invoke("ReportMissionAttempt", f.Mission, 1, BotMissionAttemptState.Failed, BotMissionReasons.LostUnits, (int?)2);
			f.Invoke("ReportMissionAttempt", f.Mission, 1, BotMissionAttemptState.Released, BotMissionReasons.Superseded, (int?)null);
			f.Invoke("ReportMissionAttempt", f.Mission, 1, BotMissionAttemptState.Progressing, null, (int?)null);

			Assert.That(f.Sink.Reports.Count, Is.EqualTo(1), "a closed attempt is not reported again, nor reopened to the sinks");
			Assert.That(f.Sink.Reports[0].State, Is.EqualTo(BotMissionAttemptState.Failed));
		}
	}
}
