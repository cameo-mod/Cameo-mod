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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BWM step 8 slice 1: the territory claim and the region-owner tally are built only once a reader has armed them.
	// The rule cases are pure; the source pins fix the single refresh body and the reader arming, since the claim
	// itself needs a running world to build.
	[TestFixture]
	public sealed class TerritoryLazyTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string TacticalMap() => Source("mods/Cameo/Traits/BotModules/TacticalMapBotModule.cs");

		[Test]
		public void AnUnarmedClaimIsNeverDue()
		{
			Assert.That(TacticalMapBotModule.TerritoryRefreshDue(false, 5000, 0), Is.False);
		}

		[Test]
		public void AnArmedClaimIsDueOnlyAtOrAfterItsSchedule()
		{
			Assert.That(TacticalMapBotModule.TerritoryRefreshDue(true, 99, 100), Is.False);
			Assert.That(TacticalMapBotModule.TerritoryRefreshDue(true, 100, 100), Is.True);
			Assert.That(TacticalMapBotModule.TerritoryRefreshDue(true, 250, 100), Is.True);
		}

		[Test]
		public void AnUnarmedOwnershipIsNeverDue()
		{
			Assert.That(TacticalMapBotModule.RegionOwnershipRefreshDue(false, 12, 5000, 0), Is.False);
		}

		[Test]
		public void ArmedOwnershipNeedsRegionsAndItsSchedule()
		{
			Assert.That(TacticalMapBotModule.RegionOwnershipRefreshDue(true, 0, 500, 100), Is.False, "no regions yet");
			Assert.That(TacticalMapBotModule.RegionOwnershipRefreshDue(true, 12, 99, 100), Is.False, "not yet due");
			Assert.That(TacticalMapBotModule.RegionOwnershipRefreshDue(true, 12, 100, 100), Is.True);
		}

		[Test]
		public void TheScheduleAndTheArmingReadRunOneRefreshBody()
		{
			var src = TacticalMap();
			Assert.That(Regex.Matches(src, Regex.Escape("RefreshTerritory();")).Count, Is.EqualTo(2), "the schedule and the arming read");
			Assert.That(Regex.Matches(src, Regex.Escape("void RefreshTerritory()")).Count, Is.EqualTo(1), "one body");
			Assert.That(Regex.Matches(src, Regex.Escape("RefreshRegionOwnership();")).Count, Is.EqualTo(2), "the region schedule and its arming read");
			Assert.That(Regex.Matches(src, Regex.Escape("void RefreshRegionOwnership()")).Count, Is.EqualTo(1), "one tally body");
		}

		[Test]
		public void EveryTerritoryReaderArmsBeforeItReads()
		{
			var src = TacticalMap();
			Assert.That(src, Does.Contain("public IReadOnlyCollection<CPos> Territory { get { ArmTerritory(); return territory; } }"));
			Assert.That(src, Does.Contain("public bool IsInTerritory(CPos cell) { ArmTerritory(); return territory.Contains(cell); }"));
			Assert.That(src, Does.Contain("public IReadOnlyList<ZoneTerritoryDoor> TerritoryDoors { get { ArmTerritory(); return doors; } }"));
			Assert.That(src, Does.Contain("public IReadOnlyList<CPos> GetTerritoryWall() { ArmTerritory(); return territoryWall; }"));
			Assert.That(src, Does.Contain("public IReadOnlyList<CPos> GetTerritoryFront() { ArmTerritory(); return territoryFront; }"));
			Assert.That(src, Does.Contain("public OpenRA.Player RegionOwner(int regionId)\n\t\t{\n\t\t\tArmRegionOwnership();"));
		}

		[Test]
		public void NoTerritoryGetterBuildsWithoutArming()
		{
			Assert.That(TacticalMap(), Does.Not.Contain("{ EnsureBuilt(); return territory"));
		}

		[Test]
		public void TheOverlaysDoNotArmTheClaim()
		{
			Assert.That(TacticalMap(), Does.Contain("public IReadOnlyCollection<CPos> TerritoryForOverlay() => territory;"));
		}

		[Test]
		public void TheTicksGateOnTheArmedFlagBeforeTheSchedule()
		{
			var src = TacticalMap();
			Assert.That(src, Does.Contain("if (!TerritoryRefreshDue(territoryArmed, world.WorldTick, territoryNextRefreshTick))"));
			Assert.That(src, Does.Contain("if (!RegionOwnershipRefreshDue(regionOwnershipArmed, regions.Count, world.WorldTick, regionOwnershipNextRefreshTick))"));
		}
	}
}
