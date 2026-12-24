#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// WALL-TYPE-01 (USER: a wall is a wall everywhere). Bot checks treat an actor that carries the
	// "wall" target type as a wall: it adds nothing to a Structure or Building check, while a real building still counts.
	[TestFixture]
	public sealed class WallBotTargetTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static BitSet<TargetableType> Types(params string[] names) => new(names);

		[Test]
		public void WallAddsNothingToAStructureCheck()
		{
			var structures = new WallAwareTargetTypes(Types("Structure"));
			Assert.That(structures.Overlaps(Types("Ground", "Structure", "Building", "wall")), Is.False);
		}

		[Test]
		public void ARealBuildingStillCountsForAStructureCheck()
		{
			var structures = new WallAwareTargetTypes(Types("Structure"));
			Assert.That(structures.Overlaps(Types("Ground", "Structure", "Building")), Is.True);
		}

		[Test]
		public void WallDoesNotVetoAMineCell()
		{
			var awayFromEnemy = new WallAwareTargetTypes(Types("Structure", "Defense"));
			Assert.That(awayFromEnemy.Overlaps(Types("Ground", "Structure", "Building", "wall")), Is.False);
		}

		[Test]
		public void ARealBuildingStillVetoesAMineCell()
		{
			var awayFromEnemy = new WallAwareTargetTypes(Types("Structure", "Defense"));
			Assert.That(awayFromEnemy.Overlaps(Types("Ground", "Structure", "Building")), Is.True);
			Assert.That(awayFromEnemy.Overlaps(Types("Ground", "Defense")), Is.True);
		}

		[Test]
		public void AWallStillMatchesACheckThatAsksForWalls()
		{
			var walls = new WallAwareTargetTypes(Types("wall"));
			Assert.That(walls.Overlaps(Types("Ground", "Structure", "Building", "wall")), Is.True);
		}

		[Test]
		public void ABaseWallMatchesAsItDidBefore()
		{
			// A base wall carries Ground and wall, and no Structure or Building.
			Assert.That(new WallAwareTargetTypes(Types("Ground")).Overlaps(Types("Ground", "wall")), Is.True);
			Assert.That(new WallAwareTargetTypes(Types("Structure")).Overlaps(Types("Ground", "wall")), Is.False);
		}

		[Test]
		public void AnEmptyCheckMatchesNothing()
		{
			Assert.That(new WallAwareTargetTypes(default).Overlaps(Types("Ground", "Structure", "Building", "wall")), Is.False);
		}

		[Test]
		public void TheFourCameoMinelayerSitesUseTheWallAwareCheck()
		{
			var src = Source("mods/Cameo/Traits/BotModules/ObservedMinelayerBotModule.cs");
			Assert.That(src, Does.Contain("ignoredEnemyTargetTypes.Overlaps(targetTypes)"));
			Assert.That(src, Does.Contain("awayFromAlliedTargetTypes.Overlaps(allyTypes)"));
			Assert.That(src, Does.Contain("awayFromEnemyTargetTypes.Overlaps(enemyTypes)"));
			Assert.That(src, Does.Contain("awayFromEnemyTargetTypes.Overlaps(rememberedTypes)"));
			Assert.That(src, Does.Not.Contain("Overlaps(Info.IgnoredEnemyTargetTypes)"));
			Assert.That(src, Does.Not.Contain("Overlaps(Info.AwayFromAlliedTargetTypes)"));
			Assert.That(src, Does.Not.Contain("Overlaps(Info.AwayFromEnemyTargetTypes)"));
		}

		[Test]
		public void TheSupportPowerConsiderationUsesTheWallAwareCheck()
		{
			var src = Source("engine/SupportPowerDecisionAS.cs");
			Assert.That(src, Does.Contain("typesForBots.Overlaps(a.GetEnabledTargetTypes())"));
			Assert.That(src, Does.Contain("typesForBots.Overlaps(fa.TargetTypes)"));
		}

		[Test]
		public void TheClassicSupportPowerConsiderationUsesTheWallAwareCheck()
		{
			var src = Source("engine/SupportPowerDecision.cs");
			Assert.That(src, Does.Contain("readonly WallAwareTargetTypes typesForBots;"));
			Assert.That(src, Does.Contain("typesForBots = new WallAwareTargetTypes(Types);"));
			Assert.That(src, Does.Contain("typesForBots.Overlaps(a.GetEnabledTargetTypes())"));
			Assert.That(src, Does.Contain("typesForBots.Overlaps(fa.TargetTypes)"));
			Assert.That(src, Does.Not.Contain("if (Types.Overlaps("));
		}
	}
}
