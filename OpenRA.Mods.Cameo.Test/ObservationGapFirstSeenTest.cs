#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// OBSERVATION-GAP P0 (DELTA_01 C5; DELTA_03 0cb456df N2): ObservedActor.FirstSeenTick, carried over across the Observe rebuilds.
	// Observe needs a world, so the carry-over rule is tested on the pure helper and its two call sites (live and frozen path) are pinned in the source.
	[TestFixture]
	public sealed class ObservationGapFirstSeenTest
	{
		static string Source(string relative) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules", relative)).Replace("\r\n", "\n");

		[Test]
		public void ANewIdIsFirstSeenNow()
		{
			var table = new Dictionary<uint, ObservedActor>();
			Assert.That(BotFogMemory.CarriedFirstSeenTick(table, 7, 500), Is.EqualTo(500));
		}

		[Test]
		public void ALaterSightingOfAnOldRecordKeepsItsFirstSeenTick()
		{
			// A re-sighting builds a NEW record (Observe); the first-seen tick of the record it replaces is carried over, so an
			// update of an old memory never counts as a first sight.
			var table = new Dictionary<uint, ObservedActor> { [7] = new ObservedActor { ActorID = 7, FirstSeenTick = 100, LastSeenTick = 300 } };

			var record = new ObservedActor { ActorID = 7, LastSeenTick = 900 };
			record.FirstSeenTick = BotFogMemory.CarriedFirstSeenTick(table, 7, 900);
			table[7] = record;

			Assert.That(table[7].FirstSeenTick, Is.EqualTo(100));
			Assert.That(table[7].LastSeenTick, Is.EqualTo(900));

			// And again: still the first tick.
			var again = new ObservedActor { ActorID = 7, LastSeenTick = 1500 };
			again.FirstSeenTick = BotFogMemory.CarriedFirstSeenTick(table, 7, 1500);
			Assert.That(again.FirstSeenTick, Is.EqualTo(100));
		}

		[Test]
		public void AForgottenRecordStartsFreshWhenSeenAgain()
		{
			var table = new Dictionary<uint, ObservedActor> { [7] = new ObservedActor { ActorID = 7, FirstSeenTick = 100 } };
			table.Remove(7);
			Assert.That(BotFogMemory.CarriedFirstSeenTick(table, 7, 2000), Is.EqualTo(2000));
		}

		[Test]
		public void BothObservePathsCarryTheFirstSeenTickBeforeTheAssignment()
		{
			var fog = Source("BotFogMemory.cs");
			Assert.That(fog, Does.Contain("public int FirstSeenTick;"));
			Assert.That(fog, Does.Contain("record.FirstSeenTick = CarriedFirstSeenTick(table, actor.ActorID, tick);\n\t\t\t\ttable[actor.ActorID] = record;"), "live path");
			Assert.That(fog, Does.Contain("record.FirstSeenTick = CarriedFirstSeenTick(table, fa.ID, tick);\n\t\t\t\t\ttable[fa.ID] = record;"), "frozen path");
		}
	}
}
