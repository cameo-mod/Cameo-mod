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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-WORLD-MODEL-01 step 5 slice 5 (row bwm_harvester_counts): the enemy counts per resource-map indice from remembered records. The view is pure; the wiring is pinned from source text.
	[TestFixture]
	public sealed class TeamHarvesterCountsTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string part) => (text.Length - text.Replace(part, string.Empty).Length) / part.Length;

		// Three indices in one row, 10 cells apart, scan radius 6, three columns: indice 0 | 1 | 2.
		static IndiceEnemyView Row() => new(
			[new CPos(0, 0), new CPos(10, 0), new CPos(20, 0)],
			3,
			1,
			6);

		// A 3 x 2 grid: indices 0 1 2 / 3 4 5, centres 10 cells apart, scan radius 6.
		static IndiceEnemyView Grid() => new(
			[new CPos(0, 0), new CPos(10, 0), new CPos(20, 0), new CPos(0, 10), new CPos(10, 10), new CPos(20, 10)],
			3,
			2,
			6);

		[Test]
		public void AnEdgeIndiceNeverReadsTheOtherEndOfTheNextRow()
		{
			var view = Grid();
			view.Add(new CPos(0, 10), false);
			view.Nearby(2, out var count, out var unit, out var enemyBase);
			Assert.That((count, unit, enemyBase), Is.EqualTo((3, 0, 0)), "indice 3 is the first of the next row, not a neighbour of the last indice of row 0: the engine's neighbour set has 3 here");
			view.Nearby(1, out count, out unit, out _);
			Assert.That((count, unit), Is.EqualTo((5, 1)), "indice 3 is a neighbour of indice 1 (diagonal)");
		}

		[Test]
		public void TheSiteReadReturnsTheFiveValuesOfTheSeam()
		{
			var view = Grid();
			view.Add(new CPos(10, 10), false);
			view.Add(new CPos(10, 10), true);
			view.Add(new CPos(0, 10), false);
			view.SetFriendly(3, 0, 1);
			view.Site(4, out var ownUnit, out var ownBase, out var neighbourCount, out var nearbyUnit, out var nearbyBase);
			Assert.That((ownUnit, ownBase, neighbourCount, nearbyUnit, nearbyBase), Is.EqualTo((1, 1, 5, 0, 0)), "own raw 1 unit 1 base; five neighbours; indice 3's one unit is cancelled by its friendly one");
		}

		[Test]
		public void CountInBoxKeepsTheCornersACircleWouldDrop()
		{
			var view = Grid();
			view.Add(new CPos(5, 5), false);
			view.CountInBox(new CPos(0, 0), 5, out var baseCount, out var unitCount);
			Assert.That((baseCount, unitCount), Is.EqualTo((0, 1)), "a corner of the box: 5,5 is inside the box of half-side 5 though 7.07 cells away");
			view.CountNear(new CPos(0, 0), 5, out baseCount, out unitCount);
			Assert.That((baseCount, unitCount), Is.EqualTo((0, 0)), "the circle of radius 5 drops it");
		}

		[Test]
		public void ARecordLandsInEveryIndiceWhoseScanCircleHoldsIt()
		{
			var view = Row();
			view.Add(new CPos(5, 0), false);
			view.Raw(0, out var base0, out var unit0);
			view.Raw(1, out var base1, out var unit1);
			view.Raw(2, out var base2, out var unit2);
			Assert.That((base0, unit0, base1, unit1, base2, unit2), Is.EqualTo((0, 1, 0, 1, 0, 0)), "five cells from two centres, both circles hold it; the third is too far");
			view.Add(new CPos(0, 7), true);
			view.Raw(0, out base0, out unit0);
			Assert.That((base0, unit0), Is.EqualTo((0, 1)), "seven cells from the centre is outside the radius 6 circle");
			view.Add(new CPos(0, 6), true);
			view.Raw(0, out base0, out unit0);
			Assert.That((base0, unit0), Is.EqualTo((1, 1)), "six cells is on the circle and counts; a base is counted as a base");
		}

		[Test]
		public void TheOwnTestIsRawAndTheNeighbourSumFloorsOnceNotPerIndice()
		{
			var view = Row();
			view.Add(new CPos(0, 0), false);
			view.Add(new CPos(0, 0), false);
			view.SetFriendly(0, 0, 5);
			Assert.That(view.OwnEnemyPresent(0), Is.True, "the own test ignores the friendly count: two enemy units are present");
			Assert.That(view.OwnEnemyPresent(2), Is.False);

			view.SetFriendly(0, 0, 0);
			view.SetFriendly(2, 0, 3);
			view.Nearby(1, out var unit, out _);
			Assert.That(unit, Is.EqualTo(0), "(2 - 0) + (0 - 3) = -1 floors to 0 once; flooring each neighbour first would give 2");
		}

		[Test]
		public void TheNeighbourLoopMirrorsTheEngineAndSkipsTheOwnIndice()
		{
			var view = Row();
			view.Add(new CPos(10, 0), false);
			view.Nearby(1, out var unit, out _);
			Assert.That(unit, Is.EqualTo(0), "the own indice is not a neighbour of itself");
			view.Nearby(0, out unit, out _);
			Assert.That(unit, Is.EqualTo(1), "indice 1 is the neighbour of indice 0");
			view.Nearby(2, out unit, out _);
			Assert.That(unit, Is.EqualTo(1), "and of indice 2");
		}

		[Test]
		public void CountNearSplitsBaseAndUnitAndResetClearsTheRecords()
		{
			var view = Row();
			view.Add(new CPos(3, 3), true);
			view.Add(new CPos(4, 4), false);
			view.Add(new CPos(30, 30), false);
			view.CountNear(new CPos(3, 3), 5, out var baseCount, out var unitCount);
			Assert.That((baseCount, unitCount), Is.EqualTo((1, 1)));
			view.CountNear(new CPos(3, 3), 1, out baseCount, out unitCount);
			Assert.That((baseCount, unitCount), Is.EqualTo((1, 0)), "one cell reaches only the base");
			view.CountNear(new CPos(30, 30), 40, out baseCount, out unitCount);
			Assert.That((baseCount, unitCount), Is.EqualTo((1, 2)), "a radius wider than a bucket still finds everything within it");
			view.Reset();
			view.CountNear(new CPos(3, 3), 100, out baseCount, out unitCount);
			Assert.That((baseCount, unitCount), Is.EqualTo((0, 0)));
			Assert.That(view.OwnEnemyPresent(0), Is.False);
		}

		[Test]
		public void TheHarvesterReadsTheEnemyCountsOnlyThroughTheOneDoor()
		{
			var harvester = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(Count(harvester, "GetNearbyIndicesThreat("), Is.EqualTo(1), "the engine neighbour read is called only inside NearbyEnemyThreat");
			Assert.That(Count(harvester, "EnemyBaseCount > 0"), Is.EqualTo(1), "the engine own-indice count is read only inside IndiceHasEnemy");
			Assert.That(Count(harvester, "IndiceHasEnemy("), Is.EqualTo(4), "the definition and the three sites");
			Assert.That(Count(harvester, "NearbyEnemyThreat("), Is.EqualTo(4), "the definition and the three sites");
			Assert.That(harvester, Does.Contain("teamMemory.TryEnemyIndiceView(resourceMapModule, out enemyView);"));
			Assert.That(harvester, Does.Contain("enemyView != null ? enemyView.OwnEnemyPresent(index) : indice.EnemyBaseCount > 0 || indice.EnemyUnitCount > 0;"));
			Assert.That(harvester, Does.Contain("view.CountInBox(new CPos(bin.X * cellRadius + cellRadius / 2, bin.Y * cellRadius + cellRadius / 2), cellRadius, out var rememberedBase, out var rememberedUnit);"));
			Assert.That(Count(harvester, "RefreshEnemyView();"), Is.EqualTo(3), "once per entry point: the low-effect scan, the pool rebalance and the avoidance bins");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInYamlAndKeepsTheEngineFriendlyTerm()
		{
			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(situation, Does.Contain("public readonly bool HarvesterTeamCounts01 = false;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("HarvesterTeamCounts01: true"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotFogMemory.Team.cs"), Does.Contain("harvesterView.SetFriendly(i, indice.FriendlyBaseCount, indice.FriendlyUnitCount);"));
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.TeamMemory.cs"), Does.Contain("HarvesterCounts = \"bwm_harvester_counts\";"));
			Assert.That(situation, Does.Contain("bool IBotTeamMemory.TryEnemyIndiceView(ResourceMapBotModule map, out IndiceEnemyView view)"));
		}

		[Test]
		public void TheViewIsRebuiltOncePerWorldTickAndReadsTheDoorNotTheLiveMap()
		{
			var fog = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Team.cs");
			Assert.That(fog, Does.Contain("var recordsCurrent = sameGrid && harvesterViewTeam == serving && harvesterViewTeamGeneration == teamGeneration && harvesterViewOwnVersion == ownTableVersion;"), "the record pass is keyed on the grid, which table answered and its version, not on the tick");
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotFogMemory.cs"), Does.Contain("ownTableVersion++; // the own walk writes the own table"));
			Assert.That(fog, Does.Contain("foreach (var record in Remembered(enemy))"), "records come from the door: team table where served, else the own table");
			Assert.That(Code(fog), Does.Not.Contain("FindActorsInCircle"));
			Assert.That(Code(fog), Does.Not.Contain("ActorsInBox"));
			Assert.That(fog, Does.Contain("HARV-COUNTS DIFF tick={tick}"), "the DEV compare line");
			Assert.That(fog, Does.Contain("build_ms_window_max={harvesterWindowMaxMs:F3}"), "the DEV timer logs the window maximum, not the last value");
			Assert.That(fog, Does.Contain("if (info.VerifyTeamMemory)\n\t\t\t{\n\t\t\t\tfor (var i = 0; i < harvesterView.Length; i++)"), "only the live compare is behind the verify switch; the timer line is written in every DEV build");
		}

		static string Code(string source) => string.Join('\n', source.Split('\n').Select(l => { var i = l.IndexOf("//", StringComparison.Ordinal); return i < 0 ? l : l[..i]; }));
	}
}
