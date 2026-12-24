#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ESTIMATE_FROM_TEAM_01: with the team memory board serving, the enemy estimate is fed from the team table (one read of the records, no second walk), with the
	// same three events the own walk gives the core. Build 4: the estimate read 0 in 100 of 100 rows because nothing fed it.
	[TestFixture]
	public sealed class EstimateFromTeam01Test
	{
		const int Timeout = 750;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static ObservedActor Unit(uint id, int x, int tick, int value = 300) =>
			new ObservedActor { ActorID = id, Location = new CPos(x, x), LastSeenTick = tick, FirstSeenTick = tick, Combat = true, Value = value };

		static TeamMemoryCore<ObservedActor> Core() =>
			new TeamMemoryCore<ObservedActor>(r => r.Location, r => r.Building, r => r.LastSeenTick, r => r.FirstSeenTick);

		sealed class Reader
		{
			public readonly Dictionary<uint, ObservedActor> Held = new();
			public readonly List<string> Events = new();
			readonly List<ObservedActor> dropped = new();

			public void Replay(TeamMemoryCore<ObservedActor> core, int owner)
			{
				Events.Clear();
				BotFogMemory.ReplayTeam(Held, core.Remembered(owner), id => core.SeenNow(owner, id), id => core.Contains(owner, id), core.ForgottenInView, dropped,
					(record, known, live) => Events.Add($"sight {record.ActorID} known={known} live={live}"),
					(record, inView) => Events.Add($"gone {record.ActorID} inView={inView}"));
			}
		}

		[Test]
		public void TheReplayGivesTheCoreTheThreeEventsOfTheOwnWalk()
		{
			var core = Core();
			var reader = new Reader();

			// Pass 1: unit 1 is seen live, unit 2 comes from a frozen layer (remembered, not live).
			core.Begin();
			core.Put(0, 1, Unit(1, 2, 100), true);
			core.Put(0, 2, Unit(2, 9, 100), false);
			core.End(100, _ => false, Timeout);
			reader.Replay(core, 0);
			Assert.That(reader.Events, Is.EqualTo(new[] { "sight 1 known=False live=True", "sight 2 known=False live=False" }), "a first sighting takes the unit out of the unseen pool once");

			// Pass 2: unit 1 is still in view, unit 2 is only remembered: one live sighting of a known unit, nothing for the remembered one.
			core.Begin();
			core.Put(0, 1, Unit(1, 3, 101), true);
			core.End(101, _ => false, Timeout);
			reader.Replay(core, 0);
			Assert.That(reader.Events, Is.EqualTo(new[] { "sight 1 known=True live=True" }));
			Assert.That(reader.Held[1].Location, Is.EqualTo(new CPos(3, 3)), "the newest record is held");

			// Pass 3: nothing in view, the cell of unit 2 is seen empty, unit 1 is only remembered.
			core.Begin();
			core.End(102, cell => cell == new CPos(9, 9), Timeout);
			reader.Replay(core, 0);
			Assert.That(reader.Events, Is.EqualTo(new[] { "gone 2 inView=True" }), "seen empty: the core keeps the unit as alive somewhere");
			Assert.That(reader.Held.Keys, Is.EquivalentTo(new uint[] { 1 }), "held equals the table after every replay");

			// Pass 4: unit 1 times out with its cell out of view: the old rule, it leaves the estimate.
			core.Begin();
			core.End(101 + Timeout + 1, _ => false, Timeout);
			reader.Replay(core, 0);
			Assert.That(reader.Events, Is.EqualTo(new[] { "gone 1 inView=False" }));
			Assert.That(reader.Held, Is.Empty);

			// A pass that changes nothing gives no event.
			reader.Replay(core, 0);
			Assert.That(reader.Events, Is.Empty);
		}

		[Test]
		public void AReaderThatAsksLaterThanThePassStillLearnsTheCellWasSeenEmpty()
		{
			// Bots rebuild on different ticks: bot B replays some passes after the one that dropped the record, when the cell may be out of view again.
			var core = Core();
			var b = new Reader();
			core.Begin();
			core.Put(0, 7, Unit(7, 5, 100), true);
			core.End(100, _ => false, Timeout);
			b.Replay(core, 0);

			core.Begin();
			core.End(103, _ => true, Timeout);
			core.Begin();
			core.End(106, _ => false, Timeout);
			b.Replay(core, 0);
			Assert.That(b.Events, Is.EqualTo(new[] { "gone 7 inView=True" }), "the dropping pass's view counts, not the view at the replay");
		}

		[Test]
		public void TheCoreNotesWhatItDroppedForOneTimeoutAndASightingClearsTheNote()
		{
			var core = Core();
			core.Begin();
			core.Put(0, 1, Unit(1, 2, 100), true);
			core.Put(0, 2, Unit(2, 9, 100), true);
			core.End(100, _ => false, Timeout);
			Assert.That(core.SeenNow(0, 1), Is.True);
			Assert.That(core.SeenNow(1, 1), Is.False, "another table");
			Assert.That(core.SeenNow(5, 1), Is.False, "no such table");
			Assert.That(core.ForgottenInView(1), Is.False, "never dropped");

			core.Begin();
			Assert.That(core.SeenNow(0, 1), Is.False, "a new pass has seen nothing yet");
			core.End(200, cell => cell == new CPos(2, 2), Timeout);
			Assert.That(core.Contains(0, 1), Is.False);
			Assert.That(core.ForgottenInView(1), Is.True);

			// Unit 2 is dropped by the timeout, out of view.
			core.Begin();
			core.End(100 + Timeout + 1, _ => false, Timeout);
			Assert.That(core.Contains(0, 2), Is.False);
			Assert.That(core.ForgottenInView(2), Is.False);
			Assert.That(core.ForgottenInView(1), Is.True, "the note of tick 200 is younger than one timeout");

			// Seen again: the old note must not answer for a later drop without one (a capture moves the id to another table without a note).
			core.Begin();
			core.Put(0, 1, Unit(1, 4, 900), true);
			core.End(900, _ => false, Timeout);
			Assert.That(core.ForgottenInView(1), Is.False);

			// A note older than one timeout is pruned at the next pass; Clear drops all.
			core.Begin();
			core.Put(0, 1, Unit(1, 4, 901), true);
			core.End(901, _ => false, Timeout);
			core.Begin();
			core.End(902, cell => cell == new CPos(4, 4), Timeout);
			Assert.That(core.ForgottenInView(1), Is.True);
			core.Begin();
			core.End(902 + Timeout + 1, _ => false, Timeout);
			Assert.That(core.ForgottenInView(1), Is.False, "pruned");
			core.Clear();
			Assert.That(core.ForgottenInView(2), Is.False);
		}

		[Test]
		public void ACapturedUnitLeavesTheOldOwnerWithoutBecomingUnlocated()
		{
			var core = Core();
			var old = new Reader();
			core.Begin();
			core.Put(0, 3, Unit(3, 6, 100), true);
			core.End(100, _ => true, Timeout);
			old.Replay(core, 0);

			core.Begin();
			core.Put(1, 3, Unit(3, 6, 101), true);
			core.End(101, _ => true, Timeout);
			old.Replay(core, 0);
			Assert.That(old.Events, Is.EqualTo(new[] { "gone 3 inView=False" }), "no seen-empty note: the unit is not kept as an unlocated enemy of the old owner");
		}

		[Test]
		public void AZeroTotalWithoutAFreshSightingIsUnknownNotBeaten()
		{
			Assert.That(AttackNetCA.Known(false, 0), Is.False, "nothing seen lately and a total of 0: unknown, the blob holds");
			Assert.That(AttackNetCA.Known(true, 0), Is.True, "seen lately and nothing there: a measured 0");
			Assert.That(AttackNetCA.Known(false, 1200), Is.True, "an estimate above 0 is judged by the margin as before");
			Assert.That(AttackNetCA.Judge(false, true, false, AttackNetCA.Known(false, 0) && AttackNetCA.Beats(900, 0, AttackNetCA.Prior), true, true), Is.EqualTo(AttackNetCA.Verdict.Hold));

			var glue = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AttackNet.cs");
			Assert.That(glue, Does.Contain("var beats = AttackNetCA.Known(fresh, enemy) && AttackNetCA.Beats(value, enemy, margin);"));
		}

		[Test]
		public void AKillOrARemovalIsJudgedAgainstTheSourceThatFeedsTheCore()
		{
			// Astra F1. Served from the start: the own table is empty, the feed holds the tank. Its kill and its witnessed removal must find it.
			var own = new Dictionary<uint, ObservedActor>();
			var held = new Dictionary<uint, ObservedActor> { [5] = Unit(5, 3, 100) };
			Assert.That(BotFogMemory.Placed(true, held, own, 5, out var tank), Is.True);
			Assert.That(tank.Value, Is.EqualTo(300));

			// An id only the stale own table holds is not placed while the feed owns the core: no kill is booked for it.
			own[9] = Unit(9, 4, 50);
			Assert.That(BotFogMemory.Placed(true, held, own, 9, out _), Is.False);

			// The own walk feeds the core: the own table decides, as before; the feed's copy is not read.
			Assert.That(BotFogMemory.Placed(false, held, own, 9, out _), Is.True);
			Assert.That(BotFogMemory.Placed(false, held, own, 5, out _), Is.False);
			Assert.That(BotFogMemory.Placed(false, null, null, 5, out _), Is.False, "no table yet");
			Assert.That(BotFogMemory.Placed(true, null, own, 9, out _), Is.False);

			// The four readers ask the one door; no reader of the estimate host reads the private tables directly any more.
			var host = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs");
			Assert.That(host, Does.Contain("|| (!state.Moved.Contains(id) && EstimatePlaced(owner, state, id, out var record) && EstimateUnit(record));"), "the kill note keeps its Moved and Unlocated guards");
			var hook = host.Substring(host.IndexOf("void OnActorRemoved(Actor actor)", StringComparison.Ordinal), 1600);
			Assert.That(hook, Does.Contain("if (owner == null || owner == viewer || !estimates.TryGetValue(owner, out var state))\n\t\t\t\treturn;"));
			Assert.That(hook, Does.Contain("var known = (EstimatePlaced(owner, state, id, out var record) && EstimateUnit(record))\n\t\t\t\t|| state.Core.IsUnlocated(id);"));
			Assert.That(hook.IndexOf("if (killed.ContainsKey(id))", StringComparison.Ordinal), Is.LessThan(hook.IndexOf("var known", StringComparison.Ordinal)), "kill before removal");
			Assert.That(hook, Does.Contain("if (CellInTeamView(actor.Location))\n\t\t\t\tgoneInView[id] = (owner, viewer.World.WorldTick, false);"), "a removal out of the team's view leaves no note");
			Assert.That(Regex.Matches(host, @"!EstimateHolds\(").Count, Is.EqualTo(2), "both note prunes");
			Assert.That(Regex.Matches(host, @"tables\.TryGetValue\(").Count, Is.EqualTo(0));
		}

		[Test]
		public void TheLeaderJoinHoldsOnAnUnknownEnemyUntilTheEpisodeHoldIsSpent()
		{
			// Astra F2. Team game, armed estimate, total 0, nothing seen lately, the blob exactly at the value bar: JoinPasses says yes, the join must still wait.
			var atBar = AttackNetCA.JoinPasses(false, true, false, AttackNetCA.Beats(2070, 0, AttackNetCA.Prior), 2070, 2070);
			Assert.That(atBar, Is.True);
			var passes = AttackNetCA.JoinKnown(atBar, true, true, false, 0);
			Assert.That(passes, Is.False);
			Assert.That(AttackNetCA.JoinReleased(passes, true, true), Is.False, "held while the episode hold runs");
			Assert.That(AttackNetCA.JoinReleased(passes, true, false), Is.True, "released when it is spent: the existing bounded exit");

			Assert.That(AttackNetCA.JoinKnown(true, true, true, false, 1200), Is.True, "a stale estimate above 0 keeps the value-bar rule");
			Assert.That(AttackNetCA.JoinKnown(true, true, true, true, 0), Is.True, "a fresh measured 0");
			Assert.That(AttackNetCA.JoinKnown(true, false, true, false, 0), Is.True, "a 1v1 has no release, so it keeps the agreed behaviour");
			Assert.That(AttackNetCA.JoinKnown(true, true, false, false, 0), Is.True, "not armed: the legacy bars, a separate policy");
			Assert.That(AttackNetCA.JoinKnown(false, true, true, true, 0), Is.False, "never turns a held join into a pass");

			var glue = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AttackNet.cs");
			Assert.That(glue, Does.Contain("var passes = AttackNetCA.JoinKnown(AttackNetCA.JoinPasses(false, estimate, fresh, AttackNetCA.Beats(value, enemy, margin), value, valueBar), teamGame, estimate, fresh, enemy);\n\t\t\tif (!passes && teamGame)"));
		}

		[Test]
		public void TheHostFeedsFromTheTeamTableAndWalksNothing()
		{
			var glue = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Team.cs");
			Assert.That(glue, Does.Contain("visibleHarvesters = team.VisibleHarvesters(enemy);\n\t\t\t\tEstimateFromTeam(enemy, viewer.World.WorldTick);\n\t\t\t\treturn true;"),
				"only for an enemy the board serves this tick, after the DEV verify return");

			var feed = Source("mods/Cameo/Traits/BotModules/BotFogMemory.EstimateTeam.cs");
			Assert.That(feed, Does.Contain("if (EstimatePassBegin(enemy) is not EstimateState state)\n\t\t\t\treturn;"), "off = nothing runs; on = the pass start marks the enemy as fed");
			Assert.That(feed, Does.Contain("team.RememberedRaw(enemy)"), "one source: the team table");
			foreach (var walk in new[] { "World.Actors", "CanBeViewedByPlayer", "FrozenActorLayer", "ClassifyObserved", "Shroud", "ActorsWithTrait", "FindActorsInCircle" })
				Assert.That(feed, Does.Not.Contain(walk), "no second walk and no own sight test: " + walk);

			Assert.That(Regex.Matches(feed, @"\?\?= ").Count, Is.EqualTo(6), "the table of held records and the five delegates are made once per bot");

			// The readers of "what the core holds as placed" follow the feed.
			var host = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs");
			Assert.That(host, Does.Contain("foreach (var record in (state.TeamFed ? state.TeamHeld : Table(enemy)).Values)"));
			Assert.That(host, Does.Contain("EstimatePlaced(pair.Key, other, id, out var held) && EstimateUnit(held)"));
			Assert.That(host, Does.Contain("state.Walked = true;\n\t\t\tstate.TeamFed = false;"), "every pass start hands the core back to the own walk; the team feed takes it again at its end");
			Assert.That(Regex.Matches(feed, @"state\.TeamFed = true;").Count, Is.EqualTo(1));
		}
	}
}
