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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// AIR-GARRISON-AA-01 (rank 350, air.garrison_assumed_aa_permille): an enemy-owned garrisoned building the bot sees counts as
	// anti-air at a learned permille of one AA unit. Source pins hold the fog-honest rule and the permille arithmetic; clamps are checked on the read.
	[TestFixture]
	public sealed class AirGarrisonAA01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		const string States = "mods/CA/Traits/BotModules/Squads/States/AirStatesCA.cs";

		[Test]
		public void OnlyTheOwnerOfAGarrisonedBuildingIsReadAndNeverItsOccupants()
		{
			var src = Source(States);

			Assert.That(src, Does.Contain("static bool IsGarrisonedEnemyBuilding(Actor unit, SquadCA owner) =>"));
			Assert.That(src, Does.Contain("unit.Info.HasTraitInfo<GarrisonableInfo>() && owner.SquadManager.Player.RelationshipWith(unit.Owner) == PlayerRelationship.Enemy;"));
			Assert.That(src, Does.Not.Contain("Cargo"), "occupants are never read");
			Assert.That(src, Does.Not.Contain("Passenger"), "occupants are never read");
		}

		[Test]
		public void TheGarrisonWeightIsAddedInBothCountersAndTheDivisorIsPermille()
		{
			var src = Source(States);

			Assert.That(Count(src, "missileUnitsCount += owner.SquadManager.GarrisonAssumedAaPermille;"), Is.EqualTo(2), "one per counter");
			Assert.That(Count(src, "return missileUnitsCount / (StaticAntiAirMultiplier * 1000);"), Is.EqualTo(2), "both counters divide by 3000 permille");
			Assert.That(src, Does.Not.Contain("return missileUnitsCount / StaticAntiAirMultiplier;"), "the old unit divisor is gone");
		}

		[Test]
		public void TheRangeCounterOnlyCountsAGarrisonInsideTheDangerRadius()
		{
			var src = Source(States);

			Assert.That(src, Does.Contain("if (IsGarrisonedEnemyBuilding(unit, owner) && (unit.CenterPosition - loc).HorizontalLength <= WDist.FromCells(owner.SquadManager.Info.DangerScanRadius).Length)"));
		}

		[Test]
		public void TheWeightIsALearnedPermilleWithAPriorOfOneAndAClampOfZeroToFourThousand()
		{
			var src = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.GarrisonAA.cs");

			Assert.That(src, Does.Contain("public const string GarrisonAssumedAaKnob = \"air.garrison_assumed_aa_permille\";"));
			Assert.That(src, Does.Contain("RefineryLearn.Resolve(garrisonAaKnobs, GarrisonAssumedAaKnob, Info.GarrisonAssumedAaPermille, 0, 4000)"));

			var info = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.GarrisonAA.cs");
			Assert.That(info, Does.Contain("public readonly int GarrisonAssumedAaPermille = 1000;"));
		}

		[Test]
		public void TheClampsHoldWithNoProvider()
		{
			Assert.That(RefineryLearn.Resolve(null, SquadManagerBotModuleCA.GarrisonAssumedAaKnob, 1000, 0, 4000), Is.EqualTo(1000), "the prior");
			Assert.That(RefineryLearn.Resolve(null, SquadManagerBotModuleCA.GarrisonAssumedAaKnob, -5, 0, 4000), Is.EqualTo(0));
			Assert.That(RefineryLearn.Resolve(null, SquadManagerBotModuleCA.GarrisonAssumedAaKnob, 9000, 0, 4000), Is.EqualTo(4000));
		}

		[Test]
		public void TheWeightIsNotATypeList()
		{
			var src = Source(States);

			Assert.That(src, Does.Not.Contain("\"civilian"), "roles come from traits, not type lists");
			Assert.That(Count(src, "IsGarrisonedEnemyBuilding("), Is.EqualTo(3), "definition plus the two counters");
		}
	}
}
