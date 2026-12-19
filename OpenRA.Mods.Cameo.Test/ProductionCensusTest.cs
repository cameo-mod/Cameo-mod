#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA;

namespace OpenRA.Mods.Cameo.Test
{
	// T7 P0-a (PLAYTEST_D_PICK_HELPERS_FIX_DESIGN_03_DELTA, Opus conditions d444d058): the shared production census. The pure core is tested directly with fake rows
	// (no ProductionQueue instance); the engine adapter and the consumers are pinned in source (no queue world fixture exists). Operation counts, not wall clock.
	[TestFixture]
	public sealed class ProductionCensusTest
	{
		const int MaxAge = 250;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly string Bots = "mods/CA/Traits/BotModules/";

		static ProductionQueueId Q(uint actor, int index = 0) => new(actor, index);

		static ActorInfo Item(string name) => new(name);

		static List<ProductionQueueId> Ids(params ProductionQueueId[] ids) => ids.OrderBy(i => i).ToList();

		static void Read(ProductionCensusCore core, int index, int tick, ProductionQueueKind kind, params string[] names) =>
			core.AcceptChunk(index, true, names.Select(Item).ToList(), false, kind, "q", true, false, 1, tick);

		// ----- T1 unknown is never zero -----

		[Test]
		public void NoTickYetIsUnavailableAndDefers()
		{
			var core = new ProductionCensusCore();
			Assert.That(core.State(0, MaxAge), Is.EqualTo(ProductionCensusState.Unavailable));
			var pick = ProductionCensusPick.Cheapest(core.State(0, MaxAge), new List<CensusCandidate>(), _ => 1);
			Assert.That(pick.Outcome, Is.EqualTo(CensusOutcome.Defer));
			Assert.That(pick.IsFact, Is.False);
		}

		[Test]
		public void RowsNotYetReadAreIncompleteAndResume()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(1), Q(2)));
			Assert.That(core.State(0, MaxAge), Is.EqualTo(ProductionCensusState.Incomplete));
			var pick = ProductionCensusPick.Cheapest(core.State(0, MaxAge), new List<CensusCandidate>(), _ => 1);
			Assert.That(pick.Outcome, Is.EqualTo(CensusOutcome.Resume), "an empty, incomplete census is never 'nothing buildable'");

			Read(core, 0, 0, ProductionQueueKind.PlayerShared, "powr");
			Assert.That(core.State(0, MaxAge), Is.EqualTo(ProductionCensusState.Incomplete), "one row read of two");

			Read(core, 1, 1, ProductionQueueKind.BuildingHosted);
			Assert.That(core.State(1, MaxAge), Is.EqualTo(ProductionCensusState.Complete));
			var none = ProductionCensusPick.Cheapest(core.State(1, MaxAge), new List<CensusCandidate>(), _ => 1);
			Assert.That(none.Outcome, Is.EqualTo(CensusOutcome.NoneBuildable), "only a complete census may say none");
			Assert.That(none.IsFact, Is.True);
		}

		[Test]
		public void AQueueFreePlayerWithATickIsCompleteAndNone()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids());
			Assert.That(core.State(0, MaxAge), Is.EqualTo(ProductionCensusState.Complete), "no producer at all is a fact, not an unknown");
		}

		// ----- T2 hybrid shape -----

		[Test]
		public void HybridUnitsComeFromTheBuildingHostedRow()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(1), Q(9)));
			Read(core, 0, 0, ProductionQueueKind.PlayerShared, "powr", "barr");
			Read(core, 1, 0, ProductionQueueKind.BuildingHosted, "e1", "e2");

			var list = new List<CensusCandidate>();
			core.Candidates(i => i.Name.StartsWith("e", StringComparison.Ordinal), list);
			Assert.That(list.Select(c => c.Item.Name), Is.EqualTo(new[] { "e1", "e2" }));
			Assert.That(list.All(c => c.Queue.Equals(Q(9)) && c.Kind == ProductionQueueKind.BuildingHosted), Is.True);
			var pick = ProductionCensusPick.Cheapest(core.State(0, MaxAge), list, i => i.Name == "e1" ? 100 : 200);
			Assert.That(pick.Outcome, Is.EqualTo(CensusOutcome.Picked));
			Assert.That(pick.Item.Name, Is.EqualTo("e1"));
		}

		[Test]
		public void OnlyThePlayerSharedRowCompleteIsNoneBuildableForUnits()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(1)));
			Read(core, 0, 0, ProductionQueueKind.PlayerShared, "powr", "barr");
			var list = new List<CensusCandidate>();
			core.Candidates(i => i.Name.StartsWith("e", StringComparison.Ordinal), list);
			var pick = ProductionCensusPick.Cheapest(core.State(0, MaxAge), list, _ => 1);
			Assert.That(pick.Outcome, Is.EqualTo(CensusOutcome.NoneBuildable), "the old bug is detectable and, with a complete census, correct");
		}

		// ----- T3 identity -----

		[Test]
		public void QueueIdentityIsActorAndTraitIndex()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(5, 0), Q(5, 1), Q(6, 0), Q(7, 0)));
			Assert.That(core.Rows.Select(r => r.Id).Distinct().Count(), Is.EqualTo(4));
			Read(core, 0, 0, ProductionQueueKind.BuildingHosted, "tank");
			Read(core, 2, 0, ProductionQueueKind.BuildingHosted, "tank");
			var list = new List<CensusCandidate>();
			core.Candidates(null, list);
			Assert.That(list.Count, Is.EqualTo(2), "the same item offered by two queues is two (item, queue) pairs");
			Assert.That(list.Select(c => c.Queue).Distinct().Count(), Is.EqualTo(2));
		}

		[Test]
		public void ARowOfADestroyedProducerVanishesAtOnce()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(5), Q(6)));
			Read(core, 0, 0, ProductionQueueKind.BuildingHosted, "tank");
			Read(core, 1, 0, ProductionQueueKind.BuildingHosted, "tank");
			var gen = core.Generation;

			Assert.That(core.BeginTick(Ids(Q(6))), Is.True);
			Assert.That(core.Generation, Is.EqualTo(gen + 1));
			var list = new List<CensusCandidate>();
			core.Candidates(null, list);
			Assert.That(list.Select(c => c.Queue), Is.EqualTo(new[] { Q(6) }), "a destroyed factory's row is never counted");
		}

		[Test]
		public void AnUnchangedSetKeepsTheGeneration()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(5), Q(6)));
			var gen = core.Generation;
			Assert.That(core.BeginTick(Ids(Q(5), Q(6))), Is.False);
			Assert.That(core.Generation, Is.EqualTo(gen));
		}

		// ----- T4 parallel slots stay candidates; in flight is queued + reserved and live -----

		[Test]
		public void AFullParallelQueueIsStillACandidateWithZeroFreeSlots()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(3)));
			core.AcceptChunk(0, true, new List<ActorInfo> { Item("larva_unit") }, false, ProductionQueueKind.Larva, "larva", true, true, 0, 0);
			var list = new List<CensusCandidate>();
			core.Candidates(null, list);
			Assert.That(list.Count, Is.EqualTo(1), "no free slot is a transient NoSlot, not 'nothing buildable'");
			Assert.That(core.Rows[0].FreeSlots, Is.EqualTo(0));
		}

		[Test]
		public void InFlightIsReadLiveAndCountsQueuedPlusReservedOnce()
		{
			var src = Source(Bots + "ProductionCensusBotModule.cs");
			Assert.That(src, Does.Contain("public int InFlight(string name)"));
			Assert.That(src, Does.Contain("foreach (var queued in pair.Trait.AllQueued())"), "queued copies, live");
			Assert.That(src, Does.Contain("n += reservations.ReservedCount(info);"), "delivery reservations: disjoint from the queue, counted once");
			Assert.That(src, Does.Contain("AIUtils.SharedQueues(world)"), "the shared per-tick array, no new world scan");
			var inFlight = src.Substring(src.IndexOf("public int InFlight(string name)", StringComparison.Ordinal), 400);
			Assert.That(inFlight, Does.Not.Contain("core.Rows"), "in flight does not read the cursor-stale rows");
		}

		// ----- T5 incomplete keeps positives -----

		[Test]
		public void APositiveSurvivesANewGenerationUntilItsRowIsReadWithoutIt()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(5)));
			Read(core, 0, 0, ProductionQueueKind.BuildingHosted, "tank");

			Assert.That(core.BeginTick(Ids(Q(5), Q(6))), Is.True, "a new queue appears: a new generation");
			Assert.That(core.State(1, MaxAge), Is.EqualTo(ProductionCensusState.Incomplete));
			var list = new List<CensusCandidate>();
			core.Candidates(null, list);
			Assert.That(list.Select(c => c.Item.Name), Is.EqualTo(new[] { "tank" }), "the positive is still offered while the census is incomplete");
			var pick = ProductionCensusPick.Cheapest(core.State(1, MaxAge), list, _ => 1);
			Assert.That(pick.Outcome, Is.EqualTo(CensusOutcome.Picked));
			Assert.That(pick.IsFact, Is.False);

			Read(core, 0, 2, ProductionQueueKind.BuildingHosted); // the row is re-read and no longer lists it
			list.Clear();
			core.Candidates(null, list);
			Assert.That(list, Is.Empty);
		}

		// ----- T6 age bound -----

		[Test]
		public void ARowOlderThanTheBoundIsNeverComplete()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(5)));
			Read(core, 0, 100, ProductionQueueKind.BuildingHosted, "tank");
			Assert.That(core.State(100 + MaxAge, MaxAge), Is.EqualTo(ProductionCensusState.Complete));
			Assert.That(core.State(100 + MaxAge + 1, MaxAge), Is.EqualTo(ProductionCensusState.Incomplete));
			Assert.That(core.OldestRowAge(100 + MaxAge + 1), Is.EqualTo(MaxAge + 1));
		}

		// ----- T7 bounded resumable pass; truncation -----

		[TestCase(0)]
		[TestCase(8)]
		[TestCase(16)]
		[TestCase(64)]
		public void OnePassCoversEveryRowWithinTheBudgetPerTick(int rows)
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Enumerable.Range(1, rows).Select(i => Q((uint)i)).ToArray()));
			var seen = new HashSet<int>();
			var toRead = new List<int>();
			const int Budget = 2;
			var ticks = 0;
			while (core.State(ticks, MaxAge) != ProductionCensusState.Complete && ticks < 1000)
			{
				core.NextRows(ticks, Budget, MaxAge / 2, toRead);
				Assert.That(toRead.Count, Is.LessThanOrEqualTo(Budget), "operation count per tick is bounded");
				foreach (var i in toRead)
				{
					Read(core, i, ticks, ProductionQueueKind.BuildingHosted, "u" + i);
					seen.Add(i);
				}

				ticks++;
			}

			Assert.That(seen.Count, Is.EqualTo(rows));
			Assert.That(ticks, Is.LessThanOrEqualTo((rows + Budget - 1) / Budget), "ceil(N / budget) ticks");
		}

		[Test]
		public void ASteadyCensusReadsNothingUntilARowReachesRefreshAge()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(1), Q(2)));
			Read(core, 0, 0, ProductionQueueKind.BuildingHosted, "a");
			Read(core, 1, 0, ProductionQueueKind.BuildingHosted, "b");
			var toRead = new List<int>();
			core.NextRows(10, 2, MaxAge / 2, toRead);
			Assert.That(toRead, Is.Empty);
			core.NextRows(MaxAge / 2, 2, MaxAge / 2, toRead);
			Assert.That(toRead.Count, Is.EqualTo(2), "rows are re-read at half the age bound, so Complete holds without a gap");
		}

		[Test]
		public void ATruncatedRowStaysIncompleteAndKeepsItsPositivesUntilTheLastChunk()
		{
			var core = new ProductionCensusCore();
			core.BeginTick(Ids(Q(1)));
			Read(core, 0, 0, ProductionQueueKind.BuildingHosted, "old");
			core.AcceptChunk(0, true, new List<ActorInfo> { Item("b"), Item("a") }, true, ProductionQueueKind.BuildingHosted, "q", true, false, 1, 5);
			Assert.That(core.State(5, MaxAge), Is.EqualTo(ProductionCensusState.Incomplete), "a cut row never counts toward Complete");
			var list = new List<CensusCandidate>();
			core.Candidates(null, list);
			Assert.That(list.Select(c => c.Item.Name), Is.EqualTo(new[] { "old" }), "the previous set stays the positives");

			var toRead = new List<int>();
			core.NextRows(6, 1, MaxAge / 2, toRead);
			Assert.That(toRead, Is.EqualTo(new[] { 0 }), "the read continues next tick");
			core.AcceptChunk(0, false, new List<ActorInfo> { Item("c"), Item("a") }, false, ProductionQueueKind.BuildingHosted, "q", true, false, 1, 6);
			Assert.That(core.State(6, MaxAge), Is.EqualTo(ProductionCensusState.Complete));
			list.Clear();
			core.Candidates(null, list);
			Assert.That(list.Select(c => c.Item.Name), Is.EqualTo(new[] { "a", "b", "c" }), "sorted ordinal, de-duplicated");
		}

		// ----- T8 the picker table (18 cases) and ties -----

		static readonly object[] Table =
		{
			new object[] { ProductionCensusState.Complete, true, CensusOutcome.Picked },
			new object[] { ProductionCensusState.Complete, false, CensusOutcome.NoneBuildable },
			new object[] { ProductionCensusState.Incomplete, true, CensusOutcome.Picked },
			new object[] { ProductionCensusState.Incomplete, false, CensusOutcome.Resume },
			new object[] { ProductionCensusState.Unavailable, true, CensusOutcome.Defer },
			new object[] { ProductionCensusState.Unavailable, false, CensusOutcome.Defer },
		};

		[TestCaseSource(nameof(Table))]
		public void TheOutcomeFollowsTheStateAndWhetherCandidatesWereFound(ProductionCensusState state, bool found, CensusOutcome expected)
		{
			var list = new List<CensusCandidate>();
			if (found)
				list.Add(new CensusCandidate(Item("e1"), Q(1), ProductionQueueKind.BuildingHosted));

			Assert.That(ProductionCensusPick.Cheapest(state, list, _ => 1).Outcome, Is.EqualTo(expected));
		}

		[Test]
		public void EqualCostIsBrokenByOrdinalNameThenQueue()
		{
			var list = new List<CensusCandidate>
			{
				new(Item("zeta"), Q(1), ProductionQueueKind.BuildingHosted),
				new(Item("alpha"), Q(9), ProductionQueueKind.BuildingHosted),
				new(Item("alpha"), Q(2), ProductionQueueKind.BuildingHosted),
			};
			var pick = ProductionCensusPick.Cheapest(ProductionCensusState.Complete, list, _ => 100);
			Assert.That(pick.Item.Name, Is.EqualTo("alpha"));
			Assert.That(pick.Queue, Is.EqualTo(Q(2)), "the pick never depends on enumeration order");
		}

		[Test]
		public void NoCensusFailsClosed()
		{
			var pick = ProductionCensusPick.Cheapest((IBotProductionCensus)null, _ => true, _ => 1, new List<CensusCandidate>());
			Assert.That(pick.Outcome, Is.EqualTo(CensusOutcome.Defer));
			Assert.That(pick.State, Is.EqualTo(ProductionCensusState.Unavailable));
		}

		[Test]
		public void AZeroFigureIsWrittenOnlyForACompleteCensus()
		{
			Assert.That(ProductionCensusPick.ReportedCount(ProductionCensusState.Complete, 0), Is.EqualTo(0));
			Assert.That(ProductionCensusPick.ReportedCount(ProductionCensusState.Incomplete, 0), Is.EqualTo(-1));
			Assert.That(ProductionCensusPick.ReportedCount(ProductionCensusState.Unavailable, 0), Is.EqualTo(-1));
			Assert.That(ProductionCensusPick.ReportedCount(ProductionCensusState.Incomplete, 3), Is.EqualTo(3), "a positive is a positive");
		}

		// ----- emitted-order window (the receipt-independent in-flight term) -----

		[Test]
		public void AnEmittedOrderCountsUntilTheQueueShowsItOrTheWindowEnds()
		{
			var core = new ProductionCensusCore();
			var live = 0;
			int Live(uint producer, string name) => live;

			core.NoteEmitted(7, "e1", 100, live);
			Assert.That(core.PendingCount("e1", 101, 25, Live), Is.EqualTo(1), "the blind window is covered");
			live = 1; // the engine accepted it: the live count rose past the count before
			Assert.That(core.PendingCount("e1", 103, 25, Live), Is.EqualTo(0), "now the queue carries it: never counted twice");

			live = 0;
			core.NoteEmitted(7, "e1", 200, live);
			Assert.That(core.PendingCount("e1", 224, 25, Live), Is.EqualTo(1));
			Assert.That(core.PendingCount("e1", 225, 25, Live), Is.EqualTo(0), "a refused order ends with the window; nothing is released or reissued here");
		}

		[Test]
		public void TwoEmittedOrdersOfOneItemSettleOneAtATime()
		{
			var core = new ProductionCensusCore();
			var live = 0;
			int Live(uint producer, string name) => live;

			core.NoteEmitted(7, "e1", 100, live);
			core.NoteEmitted(7, "e1", 101, live);
			Assert.That(core.PendingCount("e1", 102, 25, Live), Is.EqualTo(2));
			live = 1;
			Assert.That(core.PendingCount("e1", 103, 25, Live), Is.EqualTo(1), "one of the two is now in the queue");
			live = 2;
			Assert.That(core.PendingCount("e1", 104, 25, Live), Is.EqualTo(0));
		}

		[Test]
		public void AnOrderOfAnotherItemOrProducerSettlesNothing()
		{
			var core = new ProductionCensusCore();
			core.NoteEmitted(7, "e1", 100, 0);
			Assert.That(core.PendingCount("e2", 101, 25, (p, n) => 5), Is.EqualTo(0));
			Assert.That(core.PendingCount("e1", 101, 25, (p, n) => p == 8 ? 5 : 0), Is.EqualTo(1), "a copy at another producer does not settle it");
		}

		// ----- source pins: the consumers, the guard, the installation -----

		static readonly string[] Consumers =
		{
			Bots + "SquadManagerBotModuleCA.RaidPackage.cs",
			Bots + "SquadManagerBotModuleCA.TankSneak.cs",
			Bots + "SquadManagerBotModuleCA.InfantryRush.cs",
			Bots + "SquadManagerBotModuleCA.PressureLog.cs",
			Bots + "SquadManagerBotModuleCA.cs",
			"mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs",
		};

		[TestCaseSource(nameof(Consumers))]
		public void NoPickPathEnumeratesThePlayersOwnQueuesAnyMore(string file)
		{
			var src = Source(file);
			Assert.That(src, Does.Not.Contain("PlayerActor.TraitsImplementing<ProductionQueue>"), file);
			Assert.That(src, Does.Not.Contain("FindUnitQueues"), file);
			Assert.That(src, Does.Not.Contain("QueuedCountOf"), file);
		}

		[Test]
		public void TheTenSitesCallTheCensusByName()
		{
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.RaidPackage.cs"), Does.Contain("CensusCheapest(").And.Contain("CensusInFlight(item)"), "sites 1 and 2");
			var sneak = Source(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(sneak, Does.Contain("CensusCheapest(").And.Contain("m.CensusInFlight(tank.Name)"), "sites 3 and 4");
			var rush = Source(Bots + "SquadManagerBotModuleCA.InfantryRush.cs");
			Assert.That(rush, Does.Contain("CensusCheapest(").And.Contain("CensusInFlight(pick.Name)"), "sites 5 and 6");
			var garrison = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(garrison, Does.Contain("ProductionCensusPick.Cheapest(Census").And.Contain("Census?.InFlight(pick.Name)"), "sites 7 and 8");
			var squad = Source(Bots + "SquadManagerBotModuleCA.cs");
			var aa = squad.Substring(squad.IndexOf("ActorInfo PickAntiAirUnit()", StringComparison.Ordinal), 900);
			var art = squad.Substring(squad.IndexOf("ActorInfo PickArtilleryUnit()", StringComparison.Ordinal), 600);
			Assert.That(aa, Does.Contain("CensusCheapest("), "site 9");
			Assert.That(art, Does.Contain("CensusCheapest("), "site 10");
		}

		[Test]
		public void ThePickCachesHoldANonNullPickInAnyStateAndANullOnlyOnComplete()
		{
			foreach (var (file, stamp) in new[]
			{
				("SquadManagerBotModuleCA.RaidPackage.cs", "raiderPickTick = now;"),
				("SquadManagerBotModuleCA.TankSneak.cs", "tankSneakPickTick = now;"),
				("SquadManagerBotModuleCA.InfantryRush.cs", "infantryRushPickTick = now;"),
			})
			{
				var src = Source(Bots + file);
				var at = src.IndexOf(stamp, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(0), file);
				// The stamp sits on the line after the `if`, behind the line break and the tabs of its block: look a full line and its indent back.
				Assert.That(src.Substring(Math.Max(0, at - 100), Math.Min(100, at)), Does.Contain("if (ProductionCensusPick.ShouldCache(result))"), file + ": the one stamp rule");
				Assert.That(src.IndexOf(stamp, at + 1, StringComparison.Ordinal), Is.EqualTo(-1), file + ": one stamp only");
			}
		}

		[Test]
		public void TheCacheRuleIsNonNullAnywhereAndNullOnlyOnComplete()
		{
			var item = Item("e1");
			Assert.That(ProductionCensusPick.ShouldCache(new CensusPickResult(CensusOutcome.Picked, ProductionCensusState.Incomplete, item, Q(1))), Is.True, "a positive from partial data is cached (Fable P1)");
			Assert.That(ProductionCensusPick.ShouldCache(new CensusPickResult(CensusOutcome.Picked, ProductionCensusState.Complete, item, Q(1))), Is.True);
			Assert.That(ProductionCensusPick.ShouldCache(new CensusPickResult(CensusOutcome.NoneBuildable, ProductionCensusState.Complete, null, default)), Is.True, "a null on Complete is a fact");
			Assert.That(ProductionCensusPick.ShouldCache(new CensusPickResult(CensusOutcome.Resume, ProductionCensusState.Incomplete, null, default)), Is.False, "a null from partial data is recomputed");
			Assert.That(ProductionCensusPick.ShouldCache(new CensusPickResult(CensusOutcome.Defer, ProductionCensusState.Unavailable, null, default)), Is.False);
		}

		[Test]
		public void TheDevCountersChargeElapsedTicksToTheStateAndTrackTheLongestIncompleteRun()
		{
			var core = new ProductionCensusCore();
			core.NoteVisit(ProductionCensusState.Unavailable, 0, 1);
			core.NoteVisit(ProductionCensusState.Incomplete, 10, 4);
			core.NoteVisit(ProductionCensusState.Incomplete, 14, 4);
			core.NoteVisit(ProductionCensusState.Complete, 30, 16);
			var c = core.Counters;
			Assert.That(c.UnavailableTicks, Is.EqualTo(1));
			Assert.That(c.IncompleteTicks, Is.EqualTo(8));
			Assert.That(c.CompleteTicks, Is.EqualTo(16));
			Assert.That(c.LongestIncompleteRun, Is.EqualTo(30), "a run is every visit that is not Complete: it starts at the first one (tick 0, Unavailable) and ends on the return to Complete (tick 30)");
			Assert.That(c.MaxVisitGap, Is.EqualTo(16));

			var afterComplete = new ProductionCensusCore();
			afterComplete.NoteVisit(ProductionCensusState.Complete, 0, 1);
			afterComplete.NoteVisit(ProductionCensusState.Incomplete, 10, 4);
			afterComplete.NoteVisit(ProductionCensusState.Incomplete, 14, 4);
			afterComplete.NoteVisit(ProductionCensusState.Complete, 30, 16);
			Assert.That(afterComplete.Counters.LongestIncompleteRun, Is.EqualTo(20), "leaving Complete (tick 10) to returning (tick 30)");
		}

		[Test]
		public void AStaggeredBotReadsRowsInProportionToTheTicksSinceItsLastVisit()
		{
			var src = Source(Bots + "ProductionCensusBotModule.cs");
			Assert.That(src, Does.Contain("BotVisitClock.Of(bot).Elapsed"));
			Assert.That(src, Does.Contain("Math.Min(16, QueuesPerTick * elapsed)"), "a pass stays about ceil(N / rows per tick) TICKS, whatever the visit gap");
			Assert.That(src, Does.Contain("core.NoteVisit("));
		}

		[Test]
		public void TheSharedQueueArrayIsKeyedByWorldAsWellAsTick()
		{
			var utils = Source("mods/CA/AIUtils.cs");
			Assert.That(utils, Does.Contain("QueueSnapshots.GetValue(world, static _ => new QueueSnapshot())"));
			Assert.That(utils, Does.Contain("foreach (var a in SharedQueues(player.World))"), "FindQueues shares the same keyed array");
		}

		[Test]
		public void TheRaidRowCarriesTheStateAndNeverPrintsAZeroForAnUnknown()
		{
			var src = Source(Bots + "SquadManagerBotModuleCA.PressureLog.cs");
			Assert.That(src, Does.Contain(".Str(\"state\", state.ToString())"));
			Assert.That(src, Does.Contain("census_longest_incomplete").And.Contain("census_max_visit_gap").And.Contain("census_gen").And.Contain("census_oldest_age"), "the DEV state counters (Fable P2)");
			Assert.That(src, Does.Contain("ProductionCensusPick.ReportedCount(state, buildable)"));
			Assert.That(src, Does.Contain("ProductionCensusPick.ReportedCount(state, matches)"));
		}

		[Test]
		public void TheCensusReadsNoDelaysAndNoSavedState()
		{
			foreach (var file in new[] { "mods/CA/ProductionCensus.cs", Bots + "ProductionCensusBotModule.cs" })
			{
				var src = Source(file);
				Assert.That(src, Does.Not.Contain("UnitDelays"), file);
				Assert.That(src, Does.Not.Contain("BuildingDelays"), file);
				Assert.That(src, Does.Not.Contain("FieldSaver"), file + ": not saved");
				Assert.That(src, Does.Not.Contain("Order.StartProduction"), file + ": issues no orders");
				Assert.That(src, Does.Not.Contain("QueueOrder"), file + ": issues no orders");
				Assert.That(src, Does.Not.Contain("Random"), file + ": deterministic, no RNG");
			}
		}

		[Test]
		public void TheCensusReadsOnlyTheOwnQueues()
		{
			var src = Source(Bots + "ProductionCensusBotModule.cs");
			Assert.That(src, Does.Contain("pair.Actor.Owner != player"));
			Assert.That(src, Does.Not.Contain("RelationshipWith"), "no enemy input");
			Assert.That(src, Does.Not.Contain("FrozenActor"));
		}

		[Test]
		public void AnEmittedRequestOrderIsNotedBeforeTheOrderIsQueuedWhetherOrNotTrackingIsArmed()
		{
			var src = Source(Bots + "UnitBuilderBotModuleCA.cs");
			var at = src.IndexOf("void EmitIntentProduction(IBot bot, Actor producer, BuildIntent intent)", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0));
			var body = src.Substring(at, 1400);
			var note = body.IndexOf("productionCensus?.NoteEmitted(producer, intent.Name);", StringComparison.Ordinal);
			var order = body.IndexOf("Order.StartProduction(producer, intent.Name, 1)", StringComparison.Ordinal);
			var tracking = body.IndexOf("buildIntents.NoteEmitted(intent, IntentTracking)", StringComparison.Ordinal);
			Assert.That(note, Is.GreaterThan(0));
			Assert.That(note, Is.LessThan(order));
			Assert.That(order, Is.LessThan(tracking), "the note does not depend on the tracking row");
		}

		[Test]
		public void TheCensusIsInstalledOnceForEveryBotWithNoCondition()
		{
			var yaml = Source("packaging/ai.yaml").Replace("\r\n", "\n");
			var at = yaml.IndexOf("\n\tProductionCensusBotModule:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0), "installed in the generic Player block");
			Assert.That(yaml.IndexOf("\n\tProductionCensusBotModule:", at + 1, StringComparison.Ordinal), Is.EqualTo(-1), "once");
			var block = yaml.Substring(at, 220);
			Assert.That(block, Does.Not.Contain("RequiresCondition"), "a bug fix for every bot: no row, no condition");
			Assert.That(block, Does.Contain("CensusQueuesPerTick: 2").And.Contain("CompleteMaxAgeTicks: 250").And.Contain("MaxItemsPerQueue: 128"));
		}

		[Test]
		public void TheSharedQueueArrayIsTheOnlySourceOfTheEngineScan()
		{
			var utils = Source("mods/CA/AIUtils.cs");
			Assert.That(utils, Does.Contain("public static TraitPair<ProductionQueue>[] SharedQueues(World world)"));
			var trait = Source(Bots + "ProductionCensusBotModule.cs");
			Assert.That(trait, Does.Not.Contain("ActorsWithTrait<ProductionQueue>"), "no second whole-world scan");
		}
	}
}
