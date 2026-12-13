#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Test.TestFixtures;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-WORLD-MODEL-01 step 5 slice 2 (row bwm_team_regions): the region roll-up is one pure function shared by the per-bot path and the team board; the wiring is pinned from source text.
	[TestFixture]
	public sealed class TeamRegionsTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// A 16x16 map, 8-cell regions: a 2x2 grid, indices 0 1 / 2 3, centres (4,4) (12,4) (4,12) (12,12).
		static RegionMemory Space() => new(new CPos(0, 0), new CPos(15, 15), 8);

		static ObservedActor Rec(uint id, CPos at, int value, int last, bool combat = false, bool defence = false, bool econ = false) =>
			new() { ActorID = id, Location = at, Value = value, LastSeenTick = last, Combat = combat, Defence = defence, Harvester = econ };

		[Test]
		public void TheRollUpSumsValuesPerRegionInActorIdOrderAndKeepsTheNewestSighting()
		{
			var records = new[] { Rec(9, new CPos(5, 5), 300, 50, combat: true), Rec(3, new CPos(6, 2), 100, 90, combat: true), Rec(5, new CPos(13, 3), 700, 10, defence: true), Rec(7, new CPos(2, 2), 40, 20, econ: true) };
			var regions = RegionRollup.Build(Space(), records, _ => false, 100);

			Assert.That(regions.Length, Is.EqualTo(4));
			Assert.That(regions[0].ArmyValue, Is.EqualTo(400));
			Assert.That(regions[0].EconomyValue, Is.EqualTo(40));
			Assert.That(regions[0].LastSeenTick, Is.EqualTo(90), "the newest sighting in the region");
			Assert.That(regions[1].DefenceValue, Is.EqualTo(700));
			Assert.That(regions[2], Is.Null, "never seen, centre not visible");
			Assert.That(regions[3], Is.Null);
		}

		[Test]
		public void ARegionCentreSeenByAnyMemberIsAnObservationEvenWithNoRecord()
		{
			var records = new[] { Rec(1, new CPos(5, 5), 100, 40, combat: true) };

			// The bot sees nothing; an ally sees the centre of region 2 (4,12) and of region 0 (4,4).
			Func<CPos, bool> allySees = c => c == new CPos(4, 12) || c == new CPos(4, 4);
			var team = RegionRollup.Build(Space(), records, allySees, 200);
			Assert.That(team[2], Is.Not.Null, "an empty region an ally sees counts as observed");
			Assert.That(team[2].EverSeen, Is.True);
			Assert.That(team[2].LastSeenTick, Is.EqualTo(200));
			Assert.That(team[3], Is.Null, "nobody sees region 3");

			var own = RegionRollup.Build(Space(), records, _ => false, 200);
			Assert.That(own[2], Is.Null, "the bot alone did not see it");
			Assert.That(RegionRollup.Differences(own, team), Is.EqualTo(1), "exactly the ally-seen empty region differs");
		}

		[Test]
		public void ARegionWithARecordBecomesEverSeenWhenItsCentreIsVisibleAndStaysSeenOtherwise()
		{
			var records = new[] { Rec(1, new CPos(5, 5), 100, 40, combat: true) };
			var regions = RegionRollup.Build(Space(), records, _ => true, 60);
			Assert.That(regions[0].EverSeen, Is.True);
			Assert.That(regions[0].LastSeenTick, Is.EqualTo(40), "a record's own sighting tick, not the pass tick");
		}

		[Test]
		public void TheStampOfOneBotNeverReachesTheSharedRegion()
		{
			var shared = RegionRollup.Build(Space(), new[] { Rec(1, new CPos(5, 5), 100, 40, combat: true) }, _ => false, 60);
			var botCopy = (RegionMemory.Region[])shared.Clone();
			botCopy[0] = RegionRollup.Clone(botCopy[0]);
			botCopy[0].FailedSiegeCount = 3;
			botCopy[0].LastFailedSiegeTick = 55;

			Assert.That(shared[0].FailedSiegeCount, Is.Zero, "the team's region is untouched");
			Assert.That(botCopy[0].ArmyValue, Is.EqualTo(shared[0].ArmyValue), "the copy carries the remembered values");
			Assert.That(RegionRollup.Differences(shared, botCopy), Is.Zero, "failed-siege stamps are not remembered values");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedOnceAndTheWiringIsPinned()
		{
			var info = new MasterAiBotModuleInfo();
			Assert.That(info.TeamRegions01, Is.False, "off in code");

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai.Split(new[] { "TeamRegions01: true" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1));
			Assert.That(ai, Does.Contain("\t\tTeamMemory01: true\n"));

			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(situation, Does.Contain("public readonly bool TeamRegions01 = false;"));
			Assert.That(situation, Does.Contain("RegionRollup.Build(regions, observed, player.Shroud.IsVisible, player.World.WorldTick);"), "the per-bot path runs the same roll-up code");
			Assert.That(situation, Does.Contain("var teamRegions = fogMemory.TeamRegions(enemy, regions, tick);"));
			Assert.That(situation, Does.Contain("(RegionMemory.Region[])teamRegions.Clone()"), "the bot never holds the shared array itself");
			Assert.That(situation, Does.Contain("if (sharedRegions)\n\t\t\t\t\t\t\t\tstampedRegions[kv.Key] = RegionRollup.Clone(stampedRegions[kv.Key]);"), "a failed-siege stamp goes on a copy of a shared region");

			var glue = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Team.cs");
			Assert.That(glue, Does.Contain("if (!info.TeamRegions01 || ablateTeamRegions.Off(viewer, AblationIds.TeamRegions) || !TeamReads(enemy))\n\t\t\t\treturn null;"));

			var board = Source("mods/Cameo/Traits/BotModules/BotTeamMemory.cs");
			Assert.That(board, Does.Contain("if (enemy == null || core.Tick != tick || !covered.TryGetValue(enemy, out var owner))\n\t\t\t\treturn null;"), "only an enemy the board served this tick");
			Assert.That(board, Does.Contain("RegionRollup.Build(space, core.Remembered(owner), anyMemberSees, tick)"), "a centre counts as seen when any living member sees it");
			Assert.That(board, Does.Contain("cache.Get(core.Generation, space, () => RegionRollup.Build(space, core.Remembered(owner), anyMemberSees, tick))"), "one roll-up per pass and index space");

			Assert.That(AblationIds.TeamRegions, Is.EqualTo("bwm_team_regions"));
		}

		[Test]
		public void TheSharedRollUpIsKeyedOnThePassGenerationAndTheIndexSpaceTopologyObject()
		{
			var cache = new RegionRollupCache();
			var grid = Space();
			var builds = 0;
			RegionMemory.Region[] Build() { builds++; return new RegionMemory.Region[4]; }

			var first = cache.Get(1, grid, Build);
			Assert.That(cache.Get(1, grid, Build), Is.SameAs(first), "the same pass and the same space share one roll-up");
			Assert.That(builds, Is.EqualTo(1));
			Assert.That((cache.Built, cache.Shared), Is.EqualTo((1, 1)));

			Assert.That(cache.Get(2, grid, Build), Is.Not.SameAs(first), "a new pass builds again");
			Assert.That(builds, Is.EqualTo(2));

			// Two bots, two topology objects with the same counter, cell count and cell size: NOT one index space.
			var topA = new FakeZoneTopology { Generation = 3 };
			var topB = new FakeZoneTopology { Generation = 3 };
			var zonedA = new RegionMemory(new CPos(0, 0), new CPos(15, 15), 8, topA);
			var zonedB = new RegionMemory(new CPos(0, 0), new CPos(15, 15), 8, topB);
			var forA = cache.Get(2, zonedA, Build);
			var forB = cache.Get(2, zonedB, Build);
			Assert.That(forB, Is.Not.SameAs(forA), "a topology object of its own is its own index space");
			Assert.That(cache.Get(2, zonedB, Build), Is.SameAs(forB), "the same topology object shares");
			Assert.That(zonedA.ZoneSource, Is.SameAs(topA));
			Assert.That(grid.ZoneSource, Is.Null, "the grid has no topology");
		}
	}
}
