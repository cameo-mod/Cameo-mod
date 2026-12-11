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

namespace OpenRA.Mods.Cameo.Test
{
	// SHARED-INDEX-02 slice 1b (Fable census G1 ruling, Option A): an own live unit that leaves the world (a transport, a garrison, a hangar) is kept under Stowed
	// alone, with its own version, so Unit + Stowed counts what an IPositionable trait walk without an IsInWorld test counts. It leaves Stowed on re-add, on
	// dispose and on owner change.
	[TestFixture]
	public sealed class SharedIndex02Slice1bTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OnlyAnOwnLiveUnitIsStowed()
		{
			var unit = OwnAssetClass.Unit | OwnAssetClass.Combat;
			Assert.That(BotOwnAssetIndex.StowOnRemove(false, false, true, unit), Is.True, "it entered a transport");
			Assert.That(BotOwnAssetIndex.StowOnRemove(true, false, true, unit), Is.False, "killed");
			Assert.That(BotOwnAssetIndex.StowOnRemove(false, true, true, unit), Is.False, "disposed (WillDispose is set before the frame-end World.Remove)");
			Assert.That(BotOwnAssetIndex.StowOnRemove(false, false, false, unit), Is.False, "not ours");
			Assert.That(BotOwnAssetIndex.StowOnRemove(false, false, true, OwnAssetClass.Building), Is.False, "a building is never stowed");
		}

		[Test]
		public void AStowedEntryLeavesOnDisposeOwnerChangeOrReturn()
		{
			Assert.That(BotOwnAssetIndex.StowedStale(false, false, true, false), Is.False, "alive, ours, still out of the world: kept");
			Assert.That(BotOwnAssetIndex.StowedStale(true, false, true, false), Is.True, "killed inside its transport");
			Assert.That(BotOwnAssetIndex.StowedStale(false, true, true, false), Is.True, "disposed inside its transport");
			Assert.That(BotOwnAssetIndex.StowedStale(false, false, false, false), Is.True, "changed owner while out of the world");
			Assert.That(BotOwnAssetIndex.StowedStale(false, false, true, true), Is.True, "back in the world");
		}

		[Test]
		public void StowedHoldsTheUnitAloneWithItsOwnVersion()
		{
			var index = new OwnAssetIndexCore<string>();
			index.Add(5, OwnAssetClass.Unit | OwnAssetClass.Combat, "tank");
			var building = index.VersionOf(OwnAssetClass.Building);
			var stowed = index.VersionOf(OwnAssetClass.Stowed);
			var census = index.CountOf(OwnAssetClass.Unit) + index.CountOf(OwnAssetClass.Stowed);

			// What Removed does for a unit that enters a transport: Add replaces its classes with Stowed alone.
			index.Add(5, OwnAssetClass.Stowed, "tank");
			Assert.That(index.ClassesOf(5), Is.EqualTo(OwnAssetClass.Stowed));
			Assert.That(index.CountOf(OwnAssetClass.Unit), Is.EqualTo(0));
			Assert.That(index.CountOf(OwnAssetClass.Combat), Is.EqualTo(0), "a stowed unit is in no role list");
			Assert.That(index.CountOf(OwnAssetClass.Unit) + index.CountOf(OwnAssetClass.Stowed), Is.EqualTo(census), "Unit + Stowed counts it once");
			Assert.That(index.VersionOf(OwnAssetClass.Stowed), Is.Not.EqualTo(stowed), "Stowed has its own version");
			Assert.That(index.VersionOf(OwnAssetClass.Building), Is.EqualTo(building));

			// What Added does when it unloads: back under its classes, out of Stowed.
			stowed = index.VersionOf(OwnAssetClass.Stowed);
			index.Add(5, OwnAssetClass.Unit | OwnAssetClass.Combat, "tank");
			Assert.That(index.CountOf(OwnAssetClass.Stowed), Is.EqualTo(0));
			Assert.That(index.VersionOf(OwnAssetClass.Stowed), Is.Not.EqualTo(stowed));
			Assert.That(index.CountOf(OwnAssetClass.Unit) + index.CountOf(OwnAssetClass.Stowed), Is.EqualTo(census));
		}

		[Test]
		public void TheTraitWiresStowedIntoTheEventsAndTheStaleCheck()
		{
			var trait = Source("mods/Cameo/Traits/BotModules/BotOwnAssetIndex.cs");
			Assert.That(trait, Does.Contain("if (StowOnRemove(a.IsDead, a.WillDispose, a.Owner == player, ClassOf(a.Info)))\n\t\t\t\tcore.Add(a.ActorID, OwnAssetClass.Stowed, a);\n\t\t\telse\n\t\t\t\tcore.Remove(a.ActorID);"), "Removed stows or drops");
			Assert.That(trait, Does.Contain("if (a.Owner == player)\n\t\t\t\tcore.Add(a.ActorID, ClassOf(a.Info), a);\n\t\t\telse\n\t\t\t\tcore.Remove(a.ActorID);"), "Added re-files ours and drops the rest");
			Assert.That(trait, Does.Contain("foreach (var a in core.Of(OwnAssetClass.Stowed))\n\t\t\t\tif (StowedStale(a.IsDead, a.WillDispose, a.Owner == player, a.IsInWorld))"), "the whole Stowed list every bot tick");
			Assert.That(trait, Does.Contain("(OwnAssetClass)(1 << staleSlot) == OwnAssetClass.Stowed ? Empty :"), "the paged check, which drops out-of-world entries, skips Stowed");
			Assert.That(trait, Does.Contain("foreach (var a in world.ActorsHavingTrait<IPositionable>())\n\t\t\t\tif (!a.IsInWorld && StowOnRemove("), "the seed stows initial cargo");
		}
	}
}
