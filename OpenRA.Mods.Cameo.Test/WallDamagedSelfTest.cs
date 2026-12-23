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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// WALL-TYPE-01 (USER: a wall is a wall everywhere). A damaged wall is still a wall: the mine-location readers
	// must not read it as a building, so a victim that is a wall keeps its own cell.
	[TestFixture]
	public sealed class WallDamagedSelfTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static BitSet<TargetableType> Types(params string[] names) => new(names);

		static readonly WallAwareTargetTypes UseEnemyLocation = new(Types("Structure", "Defense"));

		[Test]
		public void AVisibleAttackerWhoHitAnOwnWallGetsTheOwnCell()
		{
			var wall = Types("Ground", "Structure", "Building", "wall");
			Assert.That(ObservedMine.UsesAttackerCell(true, UseEnemyLocation.Overlaps(wall)), Is.False);
		}

		[Test]
		public void AHiddenAttackerWhoHitAnOwnWallGetsTheOwnCell()
		{
			var wall = Types("Ground", "Structure", "Building", "wall");
			Assert.That(ObservedMine.UsesAttackerCell(false, UseEnemyLocation.Overlaps(wall)), Is.False);
		}

		[Test]
		public void AVisibleAttackerWhoHitARealBuildingGetsTheAttackerCell()
		{
			var building = Types("Ground", "Structure", "Building");
			Assert.That(ObservedMine.UsesAttackerCell(true, UseEnemyLocation.Overlaps(building)), Is.True);
		}

		[Test]
		public void AHiddenAttackerWhoHitARealBuildingGetsTheOwnCell()
		{
			var building = Types("Ground", "Structure", "Building");
			Assert.That(ObservedMine.UsesAttackerCell(false, UseEnemyLocation.Overlaps(building)), Is.False);
		}

		[Test]
		public void AWallThatAsksForWallsGetsTheAttackerCellWhenVisible()
		{
			var asksForWalls = new WallAwareTargetTypes(Types("wall"));
			var wall = Types("Ground", "Structure", "Building", "wall");
			Assert.That(ObservedMine.UsesAttackerCell(true, asksForWalls.Overlaps(wall)), Is.True);
		}

		[Test]
		public void TheClassicEngineReaderUsesTheWallAwareCheck()
		{
			var src = Source("engine/MinelayerBotModule.cs");
			Assert.That(src, Does.Contain("if (!targetTypes.IsEmpty && useEnemyLocationTargetTypes.Overlaps(targetTypes))"));
			Assert.That(src, Does.Not.Contain("targetTypes.Overlaps(Info.UseEnemyLocationTargetTypes)"));
		}

		[Test]
		public void TheObservedReaderUsesTheWallAwareCheck()
		{
			var src = Source("mods/Cameo/Traits/BotModules/ObservedMinelayerBotModule.cs");
			Assert.That(src, Does.Contain("var victimWantsEnemyLocation = !targetTypes.IsEmpty && useEnemyLocationTargetTypes.Overlaps(targetTypes);"));
			Assert.That(src, Does.Not.Contain("Overlaps(Info.UseEnemyLocationTargetTypes)"));
		}
	}
}
