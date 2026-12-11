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
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// SHARED-INDEX-01 (BOT-WORLD-MODEL-01 step 2): the switch is off in code and armed in the yaml, the first reader keeps its world walk as the fallback, and the
	// registry row exists. Source-text pins (no World fixture exists for these modules), plus a print-only benchmark of the read the index replaces.
	[TestFixture]
	public sealed class OwnAssetIndexWiringTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		[Test]
		public void TheSwitchIsOffInCodeAndArmedForTheGenericBots()
		{
			var trait = Source("mods/Cameo/Traits/BotModules/BotOwnAssetIndex.cs");
			Assert.That(trait, Does.Contain("public readonly bool OwnAssetIndex01 = false;"));
			Assert.That(trait, Does.Contain("if (!Info.OwnAssetIndex01 || !player.IsBot || IsTraitDisabled)\n\t\t\t\treturn;"), "nothing is hooked with the switch off, for a human player or for a bot without the condition");
			Assert.That(trait, Does.Contain("public bool Armed => seeded && !IsTraitDisabled;"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\tBotOwnAssetIndex:\n\t\tRequiresCondition: genericbot\n\t\tOwnAssetIndex01: true\n"));
			Assert.That(Count(ai, "\tBotOwnAssetIndex:"), Is.EqualTo(1), "one index per bot");
		}

		[Test]
		public void TheIndexListensToTheWorldAndNeverWalksItAfterTheSeed()
		{
			var trait = Source("mods/Cameo/Traits/BotModules/BotOwnAssetIndex.cs");
			Assert.That(Count(trait, "world.ActorAdded += Added;"), Is.EqualTo(1));
			Assert.That(Count(trait, "world.ActorRemoved += Removed;"), Is.EqualTo(1));
			Assert.That(Count(trait, "world.ActorAdded -= Added;"), Is.EqualTo(1));
			Assert.That(Count(trait, "world.ActorRemoved -= Removed;"), Is.EqualTo(1));
			Assert.That(Count(trait, "in world.Actors)"), Is.EqualTo(1), "the seed is the only world walk");
			Assert.That(trait, Does.Not.Contain("CanBeViewedByPlayer"), "own actors only: no visibility question arises");
			Assert.That(trait, Does.Not.Contain("FindActorsInCircle"));
		}

		[Test]
		public void TheTacticalMapReadsTheIndexWhenArmedAndKeepsItsWalkOtherwise()
		{
			var map = Source("mods/Cameo/Traits/BotModules/TacticalMapBotModule.cs");
			Assert.That(Count(map, "OwnIndexedBuildings()"), Is.EqualTo(4), "three readers and the helper");
			Assert.That(map, Does.Contain("ownAssetsReader ??= new OpenRA.Mods.CA.Traits.OwnAssetsReader(player);\n\t\t\treturn ownAssetsReader.OfOrNull(OpenRA.Mods.CA.Traits.OwnAssetClass.Building);"));
			Assert.That(map, Does.Not.Contain("TraitsImplementing<OpenRA.Mods.CA.Traits.IBotOwnAssets>()"), "the lookup is the shared reader's");

			// Both fallbacks are still there, with their original tests.
			Assert.That(map, Does.Contain("if (a.IsDead || !a.IsInWorld || a.Owner != player || !a.Info.HasTraitInfo<BuildingInfo>())\n\t\t\t\t\t\tcontinue;"));
			Assert.That(map, Does.Contain("if (!a.IsDead && a.IsInWorld && a.Owner == player && a.Info.HasTraitInfo<BuildingInfo>())\n\t\t\t\t\tcells.Add(a.Location);"));

			// The indexed reads re-check life and ownership (an actor killed this tick is still listed until the world removes it).
			Assert.That(Count(map, "if (!a.IsDead && a.IsInWorld && a.Owner == player)"), Is.EqualTo(2));

			// SHARED-INDEX-02 slice 2: the base centroid (read by four refreshes) takes the index too, with the same life and ownership re-check and its walk as the fallback.
			var start = map.IndexOf("CPos? GetOwnBaseReference()", StringComparison.Ordinal);
			var end = map.IndexOf("bool BaseMoved(", start, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			var centroid = map.Substring(start, end - start);
			Assert.That(centroid, Does.Contain("var ownIndexed = OwnIndexedBuildings();\n\t\t\tif (ownIndexed != null)"));
			Assert.That(centroid, Does.Contain("foreach (var a in ownIndexed)\n\t\t\t\t{\n\t\t\t\t\tif (a.IsDead || !a.IsInWorld || a.Owner != player)\n\t\t\t\t\t\tcontinue;"));
			Assert.That(Count(centroid, "foreach (var a in world.Actors)"), Is.EqualTo(1), "the walk stays as the fallback");
			Assert.That(Count(centroid, "sumX += a.Location.X;"), Is.EqualTo(2), "both paths sum the same cells");
			Assert.That(centroid, Does.Contain("return n == 0 ? null : new CPos((int)(sumX / n), (int)(sumY / n));"));
		}

		[Test]
		public void TheArmyStagingBaseCentreReadsTheIndexWhenArmedAndKeepsItsWalkOtherwise()
		{
			var staging = Source("mods/Cameo/Traits/BotModules/ArmyStagingBotModule.cs");
			Assert.That(Count(staging, "OwnIndexedBuildings()"), Is.EqualTo(2), "one reader and the helper");
			Assert.That(staging, Does.Contain("ownAssetsReader ??= new OwnAssetsReader(player);\n\t\t\treturn ownAssetsReader.OfOrNull(OwnAssetClass.Building);"));
			Assert.That(staging, Does.Not.Contain("TraitsImplementing<IBotOwnAssets>()"), "the lookup is the shared reader's");

			// The fallback walk is still there, and one loop body with the original life and owner test serves both sources.
			Assert.That(staging, Does.Contain("ownBuildings ??= world.ActorsHavingTrait<Building>();\n\t\t\tforeach (var a in ownBuildings)\n\t\t\t{\n\t\t\t\tif (a.Owner != player || a.IsDead || !a.IsInWorld)\n\t\t\t\t\tcontinue;"));
			Assert.That(Count(staging, "world.ActorsHavingTrait<Building>()"), Is.EqualTo(1));
		}

		[Test]
		public void TheSwitchIsRegistered()
		{
			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  own_asset_index: neutral"));
			Assert.That(switches, Does.Contain("    BotOwnAssetIndex:\n      OwnAssetIndex01: true\n"));
		}

		// Print-only (no timing assert, machines differ): the read the index replaces, at 6v6 scale. Before = every bot filters the whole actor list for its own
		// buildings; after = every bot reads its index list. The equality assert is the real check.
		[Test]
		public void BenchmarkOwnBuildingReadAtSixVersusSix()
		{
			const int Bots = 12;
			const int ActorsPerBot = 500;
			const int BuildingsPerBot = 60;
			const int Rounds = 200;

			var world = new List<(uint Id, int Owner, bool Building)>();
			var indexes = Enumerable.Range(0, Bots).Select(_ => new OwnAssetIndexCore<uint>()).ToArray();
			uint next = 1;
			for (var i = 0; i < ActorsPerBot; i++)
			{
				for (var bot = 0; bot < Bots; bot++)
				{
					var building = i < BuildingsPerBot;
					world.Add((next, bot, building));
					indexes[bot].Add(next, building ? OwnAssetClass.Building : OwnAssetClass.Combat, next);
					next++;
				}
			}

			long before = 0, after = 0;
			var watch = Stopwatch.StartNew();
			for (var round = 0; round < Rounds; round++)
				for (var bot = 0; bot < Bots; bot++)
					foreach (var a in world)
						if (a.Owner == bot && a.Building)
							before += a.Id;

			var beforeMs = watch.Elapsed.TotalMilliseconds;
			watch.Restart();
			for (var round = 0; round < Rounds; round++)
				for (var bot = 0; bot < Bots; bot++)
					foreach (var id in indexes[bot].Of(OwnAssetClass.Building))
						after += id;

			var afterMs = watch.Elapsed.TotalMilliseconds;
			Assert.That(after, Is.EqualTo(before), "both reads see the same buildings");
			TestContext.Out.WriteLine($"SHARED-INDEX-01 own-building read, {Bots} bots x {Bots * ActorsPerBot} actors, per round of 12 reads: walk {beforeMs / Rounds:F4} ms, index {afterMs / Rounds:F4} ms");
		}
	}
}
