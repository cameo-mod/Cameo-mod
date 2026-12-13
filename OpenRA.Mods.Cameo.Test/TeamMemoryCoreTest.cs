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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-WORLD-MODEL-01 step 5 slice 1: the world-free core of the team enemy memory. The record rules are the per-bot BotFogMemory rules lifted out (the last test runs both on the same
	// input); the world wiring is pinned from source text in TeamMemoryWiringTest.
	[TestFixture]
	public sealed class TeamMemoryCoreTest
	{
		const int Timeout = 1000;

		sealed class Rec
		{
			public uint Id;
			public CPos Cell;
			public bool Building;
			public int Last;
			public int First;
		}

		static TeamMemoryCore<Rec> NewCore() => new(r => r.Cell, r => r.Building, r => r.Last, r => r.First);

		static readonly CPos A = new(1, 1);
		static readonly CPos B = new(20, 20);
		static readonly CPos C = new(40, 40);

		// One pass: the live sightings (owner, id, cell, building), the frozen ones, and the cells the whole team sees.
		static void Pass(TeamMemoryCore<Rec> core, int tick, IEnumerable<(int Owner, uint Id, CPos Cell, bool Building)> live, IEnumerable<(int Owner, uint Id, CPos Cell)> frozen, ISet<CPos> seenCells)
		{
			core.Begin();
			foreach (var (owner, id, cell, building) in live)
				core.Put(owner, id, new Rec { Id = id, Cell = cell, Building = building, Last = tick, First = core.FirstSeenOf(owner, id, tick) }, true);

			foreach (var (owner, id, cell) in frozen)
				if (!core.Contains(owner, id))
					core.Put(owner, id, new Rec { Id = id, Cell = cell, Building = true, Last = tick, First = tick }, false);

			core.End(tick, seenCells.Contains, Timeout);
		}

		static IEnumerable<(int, uint, CPos, bool)> Live(params (int Owner, uint Id, CPos Cell, bool Building)[] sightings) => sightings;

		static readonly IEnumerable<(int, uint, CPos)> NoFrozen = Array.Empty<(int, uint, CPos)>();
		static readonly ISet<CPos> NothingSeen = new HashSet<CPos>();

		static uint[] Ids(TeamMemoryCore<Rec> core, int owner) => core.Remembered(owner).Select(r => r.Id).ToArray();

		[Test]
		public void ObserveKeepsTheSeenRecordsInActorIdOrder()
		{
			var core = NewCore();
			Pass(core, 10, Live((0, 9, A, false), (0, 3, B, false), (0, 5, C, true)), NoFrozen, NothingSeen);
			Assert.That(Ids(core, 0), Is.EqualTo(new uint[] { 3, 5, 9 }), "actor-id order, whatever order they were fed");
			Assert.That(core.TryGet(5, out var record), Is.True);
			Assert.That(record.Cell, Is.EqualTo(C));
			Assert.That(core.TryGet(4, out _), Is.False);
			Assert.That(core.Tick, Is.EqualTo(10));
			Assert.That(core.Generation, Is.EqualTo(1));
			Assert.That(Ids(core, 1), Is.Empty, "an owner nothing was put for has no records");
			Assert.That(Ids(core, 7), Is.Empty);
			Assert.That(Ids(core, -1), Is.Empty);
		}

		[Test]
		public void OwnersKeepTheirOwnTablesAndTheGenerationGrowsPerPass()
		{
			var core = NewCore();
			Pass(core, 1, Live((0, 2, A, false), (2, 8, B, false)), NoFrozen, NothingSeen);
			Assert.That(Ids(core, 0), Is.EqualTo(new uint[] { 2 }));
			Assert.That(Ids(core, 2), Is.EqualTo(new uint[] { 8 }));
			Assert.That(Ids(core, 1), Is.Empty);
			Pass(core, 2, Live((0, 2, A, false), (2, 8, B, false)), NoFrozen, NothingSeen);
			Assert.That(core.Generation, Is.EqualTo(2));
			Assert.That(core.TryGet(8, out var r) && r.Last == 2, Is.True);
		}

		[Test]
		public void ARecordNotSeenSurvivesWhileItsCellIsDarkAndTheTimeoutIsNotUp()
		{
			var core = NewCore();
			Pass(core, 100, Live((0, 1, A, false)), NoFrozen, NothingSeen);
			Pass(core, 100 + Timeout, Live(), NoFrozen, NothingSeen);
			Assert.That(Ids(core, 0), Is.EqualTo(new uint[] { 1 }), "dark cell, exactly at the timeout: kept (the rule is strictly more than)");
			Pass(core, 100 + Timeout + 1, Live(), NoFrozen, NothingSeen);
			Assert.That(Ids(core, 0), Is.Empty, "a non-building not seen for more than the timeout is forgotten");
		}

		[Test]
		public void ABuildingNeverTimesOut()
		{
			var core = NewCore();
			Pass(core, 100, Live((0, 1, A, true)), NoFrozen, NothingSeen);
			Pass(core, 100 + 50 * Timeout, Live(), NoFrozen, NothingSeen);
			Assert.That(Ids(core, 0), Is.EqualTo(new uint[] { 1 }));
		}

		[Test]
		public void ACellCountsAsSeenAgainWhenAnyMemberSeesItSoTheTeamForgetsWhatOneMemberAloneWouldKeep()
		{
			var core = NewCore();
			Pass(core, 100, Live((0, 1, A, false), (0, 2, B, false), (0, 3, C, false)), NoFrozen, NothingSeen);

			var memberOne = new HashSet<CPos> { A };
			var memberTwo = new HashSet<CPos> { B };
			Pass(core, 150, Live(), NoFrozen, new HashSet<CPos>(memberOne.Union(memberTwo)));
			Assert.That(Ids(core, 0), Is.EqualTo(new uint[] { 3 }), "the record in member one's sight and the one in member two's sight are gone; the one in nobody's sight stays");
		}

		[Test]
		public void ARecordSeenThisPassIsNeverForgottenEvenOnASeenCell()
		{
			var core = NewCore();
			Pass(core, 100, Live((0, 1, A, false)), NoFrozen, new HashSet<CPos> { A });
			Assert.That(Ids(core, 0), Is.EqualTo(new uint[] { 1 }), "it is in sight because it is there");
		}

		[Test]
		public void AFrozenRecordIsForgottenWhenItsCellIsSeenAndIsNotAddedForAKnownId()
		{
			var core = NewCore();
			Pass(core, 100, Live((0, 1, A, false)), new[] { (0, 1u, B), (0, 2u, B) }, NothingSeen);
			Assert.That(core.TryGet(1, out var live) && live.Cell == A && !live.Building, Is.True, "the live record of id 1 is not replaced by the frozen one (the walk skips a known id)");
			Assert.That(core.TryGet(2, out var frozen) && frozen.Cell == B && frozen.First == 100, Is.True);

			Pass(core, 120, Live(), NoFrozen, new HashSet<CPos> { B });
			Assert.That(core.TryGet(2, out _), Is.False, "the frozen building's cell is in sight and it is not there: forgotten");
			Assert.That(core.TryGet(1, out _), Is.True, "the unit is on a dark cell");
		}

		[Test]
		public void TheFirstSeenTickIsCarriedAcrossSightingsAndStartsFreshAfterAForget()
		{
			var core = NewCore();
			Assert.That(core.FirstSeenOf(0, 7, 500), Is.EqualTo(500), "a new id");
			Pass(core, 500, Live((0, 7, A, false)), NoFrozen, NothingSeen);
			Pass(core, 900, Live((0, 7, B, false)), NoFrozen, NothingSeen);
			Assert.That(core.TryGet(7, out var again) && again.First == 500 && again.Last == 900, Is.True, "an update of an old memory is not a first sight");
			Pass(core, 950, Live(), NoFrozen, new HashSet<CPos> { B });
			Assert.That(core.TryGet(7, out _), Is.False, "forgotten");
			Assert.That(core.FirstSeenOf(0, 7, 1500), Is.EqualTo(1500), "seen again after a forget: a first sight");
		}

		[Test]
		public void TheViewCountsAreResetByEveryPassAndAreCountedPerMember()
		{
			var core = NewCore();
			core.Begin();
			core.AddView(0, 0);
			core.AddView(0, 2);
			core.AddView(0, 2);
			core.End(1, _ => false, Timeout);
			Assert.That(core.Views(0, 0), Is.EqualTo(1));
			Assert.That(core.Views(0, 1), Is.Zero);
			Assert.That(core.Views(0, 2), Is.EqualTo(2));
			Assert.That(core.Views(1, 0), Is.Zero, "no such owner");
			Assert.That(core.Views(0, 9), Is.Zero, "no such member");
			core.Begin();
			core.End(2, _ => false, Timeout);
			Assert.That(core.Views(0, 2), Is.Zero);
		}

		[Test]
		public void TheWriterIsTheLowestLivingMemberAndTheTableSurvivesAHandOver()
		{
			Assert.That(TeamMemoryCore<Rec>.WriterOf(new[] { true, true, true }), Is.Zero);
			Assert.That(TeamMemoryCore<Rec>.WriterOf(new[] { false, true, true }), Is.EqualTo(1), "the first member is defeated: the next one writes");
			Assert.That(TeamMemoryCore<Rec>.WriterOf(new[] { false, false, true }), Is.EqualTo(2));
			Assert.That(TeamMemoryCore<Rec>.WriterOf(new[] { false, false }), Is.EqualTo(-1), "an all-dead team has no writer");
			Assert.That(TeamMemoryCore<Rec>.WriterOf(Array.Empty<bool>()), Is.EqualTo(-1));

			// The table belongs to the board: a pass by a new writer keeps what the old writer recorded and was not seen again.
			var core = NewCore();
			Pass(core, 100, Live((0, 1, A, true), (0, 2, B, false)), NoFrozen, NothingSeen);
			Pass(core, 200, Live((0, 3, C, false)), NoFrozen, NothingSeen);
			Assert.That(Ids(core, 0), Is.EqualTo(new uint[] { 1, 2, 3 }));
		}

		[Test]
		public void ADroppedTeamHasNoRecordsAndTheGenerationStillGrows()
		{
			var core = NewCore();
			Pass(core, 100, Live((0, 1, A, true), (1, 2, B, false)), NoFrozen, NothingSeen);
			var generation = core.Generation;
			core.Clear();
			Assert.That(Ids(core, 0), Is.Empty);
			Assert.That(Ids(core, 1), Is.Empty);
			Assert.That(core.TryGet(1, out _), Is.False);
			Assert.That(core.Generation, Is.GreaterThan(generation), "a reader caching a view of the table sees the change");
		}

		[Test]
		public void TheSameInputInADifferentInsertionOrderGivesTheSameTableAndTheSameIteration()
		{
			var sightings = new[] { (0, 17u, A, false), (0, 4u, B, true), (0, 11u, C, false), (1, 6u, A, false), (1, 2u, C, true), (0, 30u, B, false) };
			var frozen = new[] { (0, 40u, B), (1, 41u, A), (0, 4u, C) };

			TeamMemoryCore<Rec> Build(IEnumerable<(int, uint, CPos, bool)> live, IEnumerable<(int, uint, CPos)> ice)
			{
				var core = NewCore();
				Pass(core, 100, live, ice, NothingSeen);
				Pass(core, 160, Live((0, 17, A, false), (1, 2, C, true)), NoFrozen, new HashSet<CPos> { B });
				return core;
			}

			var forward = Build(sightings, frozen);
			var shuffled = Build(Enumerable.Reverse(sightings), Enumerable.Reverse(frozen));
			var rotated = Build(sightings.Skip(2).Concat(sightings.Take(2)), frozen.Skip(1).Concat(frozen.Take(1)));
			foreach (var other in new[] { shuffled, rotated })
				for (var owner = 0; owner < 2; owner++)
				{
					Assert.That(Ids(other, owner), Is.EqualTo(Ids(forward, owner)), $"owner {owner}: the same ids in the same order");
					Assert.That(other.Remembered(owner).Select(r => (r.Cell, r.First, r.Last)), Is.EqualTo(forward.Remembered(owner).Select(r => (r.Cell, r.First, r.Last))));
				}

			Assert.That(Ids(forward, 0), Is.EqualTo(Ids(forward, 0).OrderBy(i => i).ToArray()), "ascending actor ids");
			Assert.That(forward.TryGet(17, out var kept), Is.True);
			Assert.That(forward.TryGet(17, out var again) && ReferenceEquals(again, kept), Is.True, "a lookup is repeatable");
			Assert.That(forward.TryGet(4, out _), Is.False, "the building at B is forgotten: B is in sight and it is not there");
		}

		[Test]
		public void TheCoreForgetsExactlyWhatBotFogMemoryForgetUnseenForgets()
		{
			// The same table and the same viewer: the per-bot rule (BotFogMemory.ForgetUnseen, internal static) and the team core must drop the same ids.
			var viewed = new HashSet<CPos> { A, B };
			var tick = 5000;
			var table = new Dictionary<uint, ObservedActor>();
			var core = new TeamMemoryCore<ObservedActor>(r => r.Location, r => r.Building, r => r.LastSeenTick, r => r.FirstSeenTick);
			var seenNow = new HashSet<uint> { 3, 9 };
			core.Begin();
			uint id = 1;
			foreach (var cell in new[] { A, B, C })
				foreach (var building in new[] { false, true })
					foreach (var last in new[] { tick - 10, tick - Timeout - 1, tick - Timeout })
					{
						var record = new ObservedActor { ActorID = id, Location = cell, Building = building, LastSeenTick = last, FirstSeenTick = last };
						table[id] = record;
						core.Put(0, id, record, seenNow.Contains(id));
						id++;
					}

			BotFogMemory.ForgetUnseen(table, seenNow, viewed.Contains, tick, Timeout);
			core.End(tick, viewed.Contains, Timeout);
			Assert.That(core.Remembered(0).Select(r => r.ActorID).ToArray(), Is.EqualTo(table.Keys.OrderBy(k => k).ToArray()));
			Assert.That(table.Count, Is.GreaterThan(0).And.LessThan((int)id - 1), "the fixture forgets some and keeps some");
		}

		[Test]
		public void N2_ACaptureMovesTheRecordToTheNewOwnerAtOnce()
		{
			var core = NewCore();
			Pass(core, 10, Live((0, 5, A, true)), NoFrozen, NothingSeen);
			Pass(core, 20, Live((1, 5, A, true)), NoFrozen, NothingSeen);
			Assert.That(Ids(core, 0), Is.Empty, "the old owner's record is gone at once");
			Assert.That(Ids(core, 1), Is.EqualTo(new uint[] { 5 }));
			Assert.That(core.TryGet(5, out var record), Is.True);
			Assert.That(record.Last, Is.EqualTo(20), "the reader gets the new owner's record, not a stale one");
		}

		[Test]
		public void N2_AStaleFrozenOwnerDoesNotUndoWhatIsInViewThisPass()
		{
			var core = NewCore();
			Pass(core, 10, Live((0, 5, A, true)), NoFrozen, NothingSeen);
			Pass(core, 20, Live((1, 5, A, true)), new[] { (0, 5u, A) }, NothingSeen);
			Assert.That(Ids(core, 0), Is.Empty, "a frozen record of the old owner does not displace the live sighting");
			Assert.That(Ids(core, 1), Is.EqualTo(new uint[] { 5 }));
		}

		[Test]
		public void ATopUpGrowsTheGenerationSoACachedViewIsInvalidated()
		{
			var core = NewCore();
			Pass(core, 10, Live((0, 5, A, true)), NoFrozen, NothingSeen);
			var before = core.Generation;
			core.Touch();
			Assert.That(core.Generation, Is.EqualTo(before + 1));
		}
	}
}
