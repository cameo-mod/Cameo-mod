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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// SHARED-INDEX-02 slice 1 (Fable plan review f206c827 points 3 and 6): the own-asset index also keeps the own units by role, armed or not, and gives one version
	// per class, so a cache over one class is not dirtied by another (a unit spawn leaves the building version alone). No reader changes in this slice.
	[TestFixture]
	public sealed class SharedIndex02Slice1Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static OwnAssetClass Classify(params TraitInfo[] traits) => BotOwnAssetIndex.Classify(new ActorInfo("t", traits), null);

		[Test]
		public void UnarmedUnitsAreIndexedByRole()
		{
			Assert.That(Classify(new MobileInfo()), Is.EqualTo(OwnAssetClass.Unit), "an unarmed unit (it was in no class before)");
			Assert.That(Classify(new MobileInfo(), new CapturesInfo()), Is.EqualTo(OwnAssetClass.Unit | OwnAssetClass.Capturer), "the engineer role");
			Assert.That(Classify(new MobileInfo(), new RepairableInfo()), Is.EqualTo(OwnAssetClass.Unit | OwnAssetClass.Repairable), "a depot-repaired vehicle");
			Assert.That(Classify(new AircraftInfo()), Is.EqualTo(OwnAssetClass.Unit | OwnAssetClass.Aircraft));
			Assert.That(Classify(new HuskInfo()), Is.EqualTo(OwnAssetClass.Unit), "Unit is exactly what ActorsHavingTrait<IPositionable> yields");
			Assert.That(Classify(new MobileInfo(), new HarvesterInfo()), Is.EqualTo(OwnAssetClass.Unit | OwnAssetClass.Harvester), "the old classes stay as they were");
			Assert.That(Classify(new BuildingInfo()), Is.EqualTo(OwnAssetClass.Building), "a building is not a unit");
			Assert.That(Classify(), Is.EqualTo(OwnAssetClass.None));
		}

		[Test]
		public void EachClassHasItsOwnVersion()
		{
			var index = new OwnAssetIndexCore<string>();
			var building = index.VersionOf(OwnAssetClass.Building);
			var unit = index.VersionOf(OwnAssetClass.Unit);

			index.Add(1, OwnAssetClass.Unit | OwnAssetClass.Capturer, "e6");
			Assert.That(index.VersionOf(OwnAssetClass.Building), Is.EqualTo(building), "a unit spawn leaves the building version alone");
			Assert.That(index.VersionOf(OwnAssetClass.Unit), Is.Not.EqualTo(unit));
			Assert.That(index.VersionOf(OwnAssetClass.Capturer), Is.Not.EqualTo(0));

			var global = index.Version;
			unit = index.VersionOf(OwnAssetClass.Unit);
			index.Add(2, OwnAssetClass.Building | OwnAssetClass.Power, "pow");
			Assert.That(index.VersionOf(OwnAssetClass.Building), Is.Not.EqualTo(building));
			Assert.That(index.VersionOf(OwnAssetClass.Unit), Is.EqualTo(unit), "a building leaves the unit version alone");
			Assert.That(index.Version, Is.Not.EqualTo(global), "the global version still moves on every change");

			building = index.VersionOf(OwnAssetClass.Building);
			Assert.That(index.Remove(1), Is.True);
			Assert.That(index.VersionOf(OwnAssetClass.Building), Is.EqualTo(building));
			Assert.That(index.VersionOf(OwnAssetClass.Unit), Is.Not.EqualTo(unit), "a removal moves the classes it left");

			var aircraft = index.VersionOf(OwnAssetClass.Aircraft);
			unit = index.VersionOf(OwnAssetClass.Unit);
			index.Clear();
			Assert.That(index.VersionOf(OwnAssetClass.Building), Is.Not.EqualTo(building), "a clear moves every class that held something");
			Assert.That(index.VersionOf(OwnAssetClass.Aircraft), Is.EqualTo(aircraft), "and leaves an empty class alone");
			Assert.That(index.VersionOf(OwnAssetClass.Unit), Is.EqualTo(unit), "the unit list was already empty");

			// Fable S1: several flags = the sum of their versions, so a cache over several classes sees every change; None = 0.
			var both = index.VersionOf(OwnAssetClass.Unit | OwnAssetClass.Building);
			Assert.That(both, Is.EqualTo(index.VersionOf(OwnAssetClass.Unit) + index.VersionOf(OwnAssetClass.Building)));
			index.Add(7, OwnAssetClass.Unit, "jeep");
			Assert.That(index.VersionOf(OwnAssetClass.Unit | OwnAssetClass.Building), Is.GreaterThan(both), "a change in either class moves the sum");
			both = index.VersionOf(OwnAssetClass.Unit | OwnAssetClass.Building);
			index.Add(8, OwnAssetClass.Aircraft, "plane");
			Assert.That(index.VersionOf(OwnAssetClass.Unit | OwnAssetClass.Building), Is.EqualTo(both), "a class outside the set does not");
			Assert.That(index.VersionOf(OwnAssetClass.None), Is.EqualTo(0));
		}

		[Test]
		public void TheTraitAndTheContractExposeThePerClassVersion()
		{
			var contract = Source("mods/CA/Traits/BotModules/IBotOwnAssets.cs");
			Assert.That(contract, Does.Contain("int VersionOf(OwnAssetClass classes);"));
			var trait = Source("mods/Cameo/Traits/BotModules/BotOwnAssetIndex.cs");
			Assert.That(trait, Does.Contain("public int VersionOf(OwnAssetClass classes) => core.VersionOf(classes);"));
			Assert.That(trait, Does.Contain("if (info.HasTraitInfo<IPositionableInfo>())\n\t\t\t\tclasses |= OwnAssetClass.Unit;"));
			Assert.That(OwnAssetIndexCore<int>.ClassCount, Is.EqualTo(14), "slice 1b added Stowed");
		}
	}
}
