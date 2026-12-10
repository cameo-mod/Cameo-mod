#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// OBSERVATION-GAP P0 (DELTA_01 C5; DELTA_03 0cb456df N2): ObservedActor.FirstSeenTick, carried over across the Observe rebuilds.
	// Observe needs a world, so a record's life runs on its two pure steps: the live path's carry (CarriedFirstSeenTick, then the assignment) and the forget
	// step (ForgetUnseen). The frozen path only adds ids not in the table, so its record is always a first sight (R_OBS_GAP_01 47cb4f3a N1).
	[TestFixture]
	public sealed class ObservationGapFirstSeenTest
	{
		const int Timeout = 1000;
		static readonly CPos Here = new(5, 5);

		// The live path of Observe for one visible actor: carry, then replace the record.
		static void Sight(Dictionary<uint, ObservedActor> table, HashSet<uint> visible, uint id, int tick, bool building = false)
		{
			visible.Add(id);
			var record = new ObservedActor { ActorID = id, Location = Here, LastSeenTick = tick, Building = building };
			record.FirstSeenTick = BotFogMemory.CarriedFirstSeenTick(table, id, tick);
			table[id] = record;
		}

		// One Observe pass: the sightings, then the forget step over everything not in view.
		static void Pass(Dictionary<uint, ObservedActor> table, int tick, bool cellInView, params uint[] seen)
		{
			var visible = new HashSet<uint>();
			foreach (var id in seen)
				Sight(table, visible, id, tick);

			BotFogMemory.ForgetUnseen(table, visible, _ => cellInView, tick, Timeout);
		}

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
		public void FirstSeenTickAfterForgetAndReAdd()
		{
			// R_OBS_GAP_01 47cb4f3a C4: seen, kept through passes out of view, forgotten on the timeout, seen again = a new first sight.
			var table = new Dictionary<uint, ObservedActor>();
			Pass(table, 100, false, 7);
			Pass(table, 400, false, 7);
			Assert.That(table[7].FirstSeenTick, Is.EqualTo(100));
			Assert.That(table[7].LastSeenTick, Is.EqualTo(400));

			Pass(table, 400 + Timeout, false);
			Assert.That(table.ContainsKey(7), Is.True, "out of view, inside the timeout: remembered");
			Assert.That(table[7].FirstSeenTick, Is.EqualTo(100));

			Pass(table, 401 + Timeout, false);
			Assert.That(table.ContainsKey(7), Is.False, "forgotten past the timeout");

			Pass(table, 2000, false, 7);
			Assert.That(table[7].FirstSeenTick, Is.EqualTo(2000), "re-added: the old first sight is not carried");

			Pass(table, 2100, false, 7);
			Assert.That(table[7].FirstSeenTick, Is.EqualTo(2000));
		}

		[Test]
		public void ABuildingIsForgottenOnlyWhenItsCellIsInViewAndStartsFreshAfter()
		{
			var table = new Dictionary<uint, ObservedActor>();
			Sight(table, new HashSet<uint>(), 9, 100, building: true);

			BotFogMemory.ForgetUnseen(table, new HashSet<uint>(), _ => false, 100 + 10 * Timeout, Timeout);
			Assert.That(table[9].FirstSeenTick, Is.EqualTo(100), "a building outlives the timeout while its cell is fogged");

			BotFogMemory.ForgetUnseen(table, new HashSet<uint> { 9 }, _ => true, 200, Timeout);
			Assert.That(table.ContainsKey(9), Is.True, "in view this pass: kept");

			BotFogMemory.ForgetUnseen(table, new HashSet<uint>(), _ => true, 300, Timeout);
			Assert.That(table.ContainsKey(9), Is.False, "its cell is in view and it is not there: forgotten");

			Sight(table, new HashSet<uint>(), 9, 5000, building: true);
			Assert.That(table[9].FirstSeenTick, Is.EqualTo(5000));
		}
	}
}
