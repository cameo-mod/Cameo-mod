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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// SHARED-INDEX-02 slice 2: one shared reader for the own-asset index, and the own-building and own-unit walks outside the expansion planner read it.
	// Source-text pins (no World fixture exists for these modules). Every reader keeps its old source as the fallback and its old owner and life test,
	// so with the index armed or not the result is the same.
	[TestFixture]
	public sealed class SharedIndex02Slice2Test
	{
		const string Mod = "mods/Cameo/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		[Test]
		public void TheReaderLooksTheIndexUpOnceAndAnswersNullWhenItIsNotArmed()
		{
			var reader = Source("mods/CA/Traits/BotModules/OwnAssetsReader.cs");
			Assert.That(reader, Does.Contain("public sealed class OwnAssetsReader"));
			Assert.That(reader, Does.Contain("if (!resolved)\n\t\t\t\t{\n\t\t\t\t\tresolved = true;\n\t\t\t\t\tassets = player?.PlayerActor?.TraitsImplementing<IBotOwnAssets>().FirstOrDefault();"), "one lookup, on the first read");
			Assert.That(reader, Does.Contain("return assets != null && assets.Armed ? assets : null;"), "Armed is asked on every read");
			Assert.That(reader, Does.Contain("return ArmedOrNull?.Of(single);"));
			Assert.That(reader, Does.Not.Contain("world.Actors"), "the reader never walks the world");
		}

		[Test]
		public void NoModuleKeepsItsOwnIndexLookup()
		{
			// The lookup pair (field + resolved flag) lived in two modules after SHARED-INDEX-01; the shared reader is the only copy now.
			foreach (var file in new[]
			{
				"TacticalMapBotModule.cs", "ArmyStagingBotModule.cs", "ArmyFirstBotModule.cs", "SpacingAdvisorBotModule.cs",
				"GarrisonContestBotModule.cs", "GarrisonContestBotModule.All.cs", "GarrisonContestBotModule.Flank.cs", "BotOwnershipWatchdog.cs",
			})
			{
				var src = Source(Mod + file);
				Assert.That(src, Does.Not.Contain("ownAssetsResolved"), file);
				Assert.That(src, Does.Not.Contain("IBotOwnAssets>()"), file);
			}
		}

		[Test]
		public void ArmyFirstReadsItsBuildingsThroughTheReaderWithTheOldTests()
		{
			var af = Source(Mod + "ArmyFirstBotModule.cs");
			Assert.That(af, Does.Contain("ownAssetsReader ??= new OwnAssetsReader(owner);\n\t\t\treturn (IEnumerable<Actor>)ownAssetsReader.OfOrNull(OwnAssetClass.Building) ?? world.ActorsHavingTrait<Building>();"));
			Assert.That(af, Does.Contain("foreach (var a in OwnBuildingsOrWalk(world, owner))\n\t\t\t\tif (a.Owner == owner && !a.IsDead && a.IsInWorld)"), "the share scan keeps its test");
			Assert.That(af, Does.Contain("hasUnitProducer = OwnBuildingsOrWalk(world, bot.Player)\n\t\t\t\t.Any(a => a.Owner == bot.Player && a.TraitsImplementing<Production>().Any());"), "the producer test is unchanged");
			Assert.That(Count(af, "world.ActorsHavingTrait<Building>()"), Is.EqualTo(1), "only the fallback");
		}

		[Test]
		public void SpacingAdvisorReadsItsBuildingsThroughTheReaderWithTheOldTest()
		{
			var spacing = Source(Mod + "SpacingAdvisorBotModule.cs");
			Assert.That(spacing, Does.Contain("foreach (var a in (IEnumerable<Actor>)ownAssetsReader.OfOrNull(OwnAssetClass.Building) ?? world.Actors)\n\t\t\t{\n\t\t\t\tif (a.Owner != player || a.IsDead || !a.IsInWorld || !a.Info.HasTraitInfo<BuildingInfo>())\n\t\t\t\t\tcontinue;"));
		}

		[Test]
		public void GarrisonContestReadsItsBuildingsThroughOneHelperInAllThreeScans()
		{
			var main = Source(Mod + "GarrisonContestBotModule.cs");
			Assert.That(main, Does.Contain("ownAssetsReader ??= new OwnAssetsReader(player);\n\t\t\treturn (IEnumerable<Actor>)ownAssetsReader.OfOrNull(OwnAssetClass.Building) ?? world.ActorsHavingTrait<Building>();"));
			Assert.That(main, Does.Contain("var buildings = OwnBuildingsOrWalk()\n\t\t\t\t.Where(a => a.Owner == player && a.IsInWorld && !a.IsDead)"), "the frontier anchor");
			Assert.That(Count(main, "world.ActorsHavingTrait<Building>()"), Is.EqualTo(1), "only the fallback");

			foreach (var part in new[] { "GarrisonContestBotModule.All.cs", "GarrisonContestBotModule.Flank.cs" })
			{
				var src = Source(Mod + part);
				Assert.That(src, Does.Contain("foreach (var b in OwnBuildingsOrWalk())\n\t\t\t{\n\t\t\t\tif (b.Owner != player || !b.IsInWorld || b.IsDead)\n\t\t\t\t\tcontinue;"), part);
				Assert.That(src, Does.Not.Contain("world.ActorsHavingTrait<Building>()"), part);
			}
		}

		[Test]
		public void TheWatchdogReadsItsUnitsThroughTheReaderWithTheOldFilter()
		{
			var dog = Source(Mod + "BotOwnershipWatchdog.cs");
			Assert.That(dog, Does.Contain("? ((IEnumerable<Actor>)ownAssetsReader.OfOrNull(OwnAssetClass.Unit) ?? world.ActorsHavingTrait<IPositionable>()).Where(a => a.Owner == player && a.IsInWorld && !a.IsDead"));
			Assert.That(Count(dog, "world.ActorsHavingTrait<IPositionable>()"), Is.EqualTo(1), "only the fallback");
		}
	}
}
