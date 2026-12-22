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
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// E-RMAP-C readers (DEV rows). The pure half (RmapLogRows and its bookkeeping classes) is linked into this assembly, so these tests run in every
	/// build. The source and yaml pins read the repository files: the writer is observation only, the census visits one region per tick after tick 10,
	/// and the DEV overlay lines exist in rules/dev/logging.yaml and nowhere in the release rules.
	/// </summary>
	[TestFixture]
	public sealed class RmapLogRowsTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static JsonElement Parse(string row)
		{
			Assert.That(row, Does.Not.Contain("\n"));
			return JsonDocument.Parse(row).RootElement.Clone();
		}

		static string[] Keys(JsonElement e) => e.EnumerateObject().Select(p => p.Name).ToArray();

		[Test]
		public void EveryRowIsOneJsonLineWithTheCommonHead()
		{
			var rows = new[]
			{
				RmapLogRows.Seat("g1", "seat_2", 1, 121, 11, 11, 24, 14, 1, 1, 90, 1500, 3, true, true, true),
				RmapLogRows.Census("g1", "seat_2", 40, 7, "partial", 67, 3, 600, 540, 12, 30, 25, 2, 1, 1, 0, 8, 3, 4, 1),
				RmapLogRows.Obs("g1", "seat_2", 250, 250, 40, 900, 120, 800, 1500, 30, 90, 4, 2, 6, 11, 5, 70, 3),
				RmapLogRows.Slow("g1", "seat_2", 300, 2500, 0, 12, 1, 3),
				RmapLogRows.Picks("g1", "seat_2", 9000, 5),
				RmapLogRows.Finish("g1", 9000, 2, 100, 0, 3, 0),
			};

			var types = new[] { "rmap_seat", "rmap_census", "rmap_obs", "rmap_slow", "picks_on_unknown", "rmap_end" };
			for (var i = 0; i < rows.Length; i++)
			{
				var e = Parse(rows[i]);
				Assert.That(Keys(e).Take(4), Is.EqualTo(new[] { "type", "game_id", "seat", "tick" }), types[i]);
				Assert.That(e.GetProperty("type").GetString(), Is.EqualTo(types[i]));
				Assert.That(e.GetProperty("game_id").GetString(), Is.EqualTo("g1"));
			}
		}

		[Test]
		public void ObsRowCarriesTheCaptureCounters()
		{
			var e = Parse(RmapLogRows.Obs("g", "seat_1", 250, 250, 3, 10, 2, 100, 200, 50, 60, 1, 0, 4, 9, 7, 80, 2));
			Assert.That(e.GetProperty("rmap_lost_before_capture").GetInt64(), Is.EqualTo(4));
			Assert.That(e.GetProperty("rmap_oldest_pending_age").GetInt64(), Is.EqualTo(9));
			Assert.That(e.GetProperty("rmap_coalesced").GetInt64(), Is.EqualTo(7));
			Assert.That(e.GetProperty("rmap_cells_sampled").GetInt64(), Is.EqualTo(80));
			Assert.That(e.GetProperty("rmap_budget_yields").GetInt64(), Is.EqualTo(2));
			Assert.That(Keys(e).TakeLast(5), Is.EqualTo(new[] { "rmap_lost_before_capture", "rmap_oldest_pending_age", "rmap_coalesced", "rmap_cells_sampled", "rmap_budget_yields" }));
			Assert.That(e.TryGetProperty("rmap_capture_missed", out _), Is.False, "the S19 counter is replaced, not kept beside the new set");
		}

		[Test]
		public void ExactShortLines()
		{
			Assert.That(RmapLogRows.Picks("g1", "seat_2", 9000, 5), Is.EqualTo("{\"type\":\"picks_on_unknown\",\"game_id\":\"g1\",\"seat\":\"seat_2\",\"tick\":9000,\"picks\":5}"));
			Assert.That(RmapLogRows.Finish("g1", 9000, 2, 100, 7, 3, 1),
				Is.EqualTo("{\"type\":\"rmap_end\",\"game_id\":\"g1\",\"seat\":\"all\",\"tick\":9000,\"seats\":2,\"census_rows\":100,\"census_dropped\":7,\"slow_rows\":3,\"slow_dropped\":1}"));
			Assert.That(RmapLogRows.Slow("g1", "seat_1", 5, 9000, 0, 4, 1, 2),
				Is.EqualTo("{\"type\":\"rmap_slow\",\"game_id\":\"g1\",\"seat\":\"seat_1\",\"tick\":5,\"handler_us\":9000,\"capture_us\":0,\"handler_calls\":4,\"captured\":1,\"peak_queue\":2,\"early\":true,\"over_budget\":false}"));
		}

		[Test]
		public void SeatRowCarriesTheFirstBotTickAndTheLateFlag()
		{
			var early = Parse(RmapLogRows.Seat("g", "seat_1", 1, 121, 11, 11, 24, 14, 10, 1, 90, 1500, 3, true, false, true));
			Assert.That(early.GetProperty("first_refresh_tick").GetInt32(), Is.EqualTo(10));
			Assert.That(early.GetProperty("first_tick_late").GetBoolean(), Is.False, "tick 10 is inside the excluded window");
			var late = Parse(RmapLogRows.Seat("g", "seat_1", 12, 121, 11, 11, 24, 14, 11, 1, 90, 1500, 3, true, false, true));
			Assert.That(late.GetProperty("first_tick_late").GetBoolean(), Is.True);
			Assert.That(late.GetProperty("explore_map").GetBoolean(), Is.False);
			Assert.That(late.GetProperty("fog").GetBoolean(), Is.True);
			Assert.That(late.GetProperty("regions").GetInt32(), Is.EqualTo(121));
		}

		[Test]
		public void CensusRowSaysWhetherEnemiesStoodThereUnseen()
		{
			var seen = Parse(RmapLogRows.Census("g", "seat_1", 40, 7, "ready", 10, 1, 600, 600, 600, 40, 40, 2, 0, 0, 0, 5, 0, 2, 0));
			Assert.That(seen.GetProperty("unseen_enemy").GetInt32(), Is.Zero);
			Assert.That(seen.GetProperty("observed_pct").GetInt32(), Is.EqualTo(100));
			var unseen = Parse(RmapLogRows.Census("g", "seat_1", 40, 7, "not_ready", 2147483647, 1, 600, 0, 0, -1, -1, 0, 0, 0, 0, 0, 0, 0, 3));
			Assert.That(unseen.GetProperty("unseen_enemy").GetInt32(), Is.EqualTo(1));
			Assert.That(unseen.GetProperty("knowledge").GetString(), Is.EqualTo("not_ready"));
			Assert.That(unseen.GetProperty("observed_pct").GetInt32(), Is.Zero);

			Assert.That(RmapLogRows.UnseenEnemy(0, 0, 0, 0), Is.False, "nobody there");
			Assert.That(RmapLogRows.UnseenEnemy(1, 0, 4, 0), Is.False, "the bot counts some");
			Assert.That(RmapLogRows.UnseenEnemy(0, 0, 0, 1), Is.True);
			Assert.That(RmapLogRows.KnowledgeName(0), Is.EqualTo("not_ready"));
			Assert.That(RmapLogRows.KnowledgeName(1), Is.EqualTo("partial"));
			Assert.That(RmapLogRows.KnowledgeName(2), Is.EqualTo("ready"));
		}

		[Test]
		public void SlowRowsFlagOnlyALateCallAtFiveMillisecondsOrMore()
		{
			Assert.That(Parse(RmapLogRows.Slow("g", "s", 10, 9000, 0, 1, 1, 1)).GetProperty("over_budget").GetBoolean(), Is.False, "tick 10 is excluded");
			Assert.That(Parse(RmapLogRows.Slow("g", "s", 11, 5000, 0, 1, 1, 1)).GetProperty("over_budget").GetBoolean(), Is.True);
			Assert.That(Parse(RmapLogRows.Slow("g", "s", 11, 0, 5000, 1, 1, 1)).GetProperty("over_budget").GetBoolean(), Is.True, "capture time counts too");
			Assert.That(Parse(RmapLogRows.Slow("g", "s", 11, 4999, 4999, 1, 1, 1)).GetProperty("over_budget").GetBoolean(), Is.False);
			Assert.That(RmapLogRows.IsSlow(1999, 1999), Is.False);
			Assert.That(RmapLogRows.IsSlow(2000, 0), Is.True);
			Assert.That(RmapLogRows.ToUs(10000, 10000000), Is.EqualTo(1000));
			Assert.That(RmapLogRows.ToUs(-5, 10000000), Is.Zero);
			Assert.That(RmapLogRows.ToUs(5, 0), Is.Zero);
		}

		[Test]
		public void ObsWindowCountsARepeatedWindowOnceAndKeepsThePeak()
		{
			var w = new RmapObsWindow();
			Assert.That(w.Look(0, 0, 0, 0, 3, 0, 0, 0, 0, 0), Is.False, "an empty window carries no work");
			Assert.That(w.PeakQueue, Is.EqualTo(3), "the peak is taken from every look");
			Assert.That(w.Look(4, 1000, 1, 5000, 3, 1, 12, 2, 6, 1), Is.True);
			Assert.That(w.Look(4, 1000, 1, 5000, 3, 1, 12, 2, 6, 1), Is.False, "the same window seen twice");
			Assert.That(w.Look(2, 600, 1, 7000, 5, 2, 30, 1, 4, 0), Is.True);
			Assert.That(w.Windows, Is.EqualTo(2));
			Assert.That(w.HandlerCalls, Is.EqualTo(6));
			Assert.That(w.Captured, Is.EqualTo(2));
			Assert.That(w.HandlerTicks, Is.EqualTo(1600));
			Assert.That(w.CaptureTicks, Is.EqualTo(12000));
			Assert.That(w.MaxHandlerTicks, Is.EqualTo(1000));
			Assert.That(w.MaxCaptureTicks, Is.EqualTo(7000));
			Assert.That(w.PeakQueue, Is.EqualTo(5));
			Assert.That(w.LostBeforeCapture, Is.EqualTo(3), "the lost sightings of two real windows");
			Assert.That(w.OldestPendingAgeTicks, Is.EqualTo(30), "a maximum, not a sum");
			Assert.That(w.Coalesced, Is.EqualTo(3));
			Assert.That(w.CellsSampled, Is.EqualTo(10));
			Assert.That(w.BudgetYields, Is.EqualTo(1));

			w.Reset();
			Assert.That(w.Windows, Is.Zero);
			Assert.That(w.PeakQueue, Is.Zero);
			Assert.That(w.OldestPendingAgeTicks, Is.Zero);
			Assert.That(w.Look(2, 600, 1, 7000, 0, 2, 30, 1, 4, 0), Is.False, "the window that straddles the boundary is not counted twice");
		}

		[Test]
		public void CensusVisitsOneRegionPerCallRoundRobinOverSeatsAndRegions()
		{
			var cursor = new RmapVisitCursor();
			var counts = new[] { 3, 3 };
			var seen = new System.Collections.Generic.List<(int, int)>();
			for (var i = 0; i < 7; i++)
			{
				Assert.That(cursor.Next(counts, out var seat, out var region), Is.True);
				seen.Add((seat, region));
			}

			Assert.That(seen, Is.EqualTo(new[] { (0, 0), (1, 0), (0, 1), (1, 1), (0, 2), (1, 2), (0, 0) }));

			var skip = new RmapVisitCursor();
			var only = new[] { 0, 2 };
			Assert.That(skip.Next(only, out var s1, out var r1), Is.True);
			Assert.That((s1, r1), Is.EqualTo((1, 0)));
			Assert.That(skip.Next(only, out var s2, out var r2), Is.True);
			Assert.That((s2, r2), Is.EqualTo((1, 1)));
			Assert.That(new RmapVisitCursor().Next(new[] { 0, 0 }, out _, out _), Is.False);
			Assert.That(new RmapVisitCursor().Next(Array.Empty<int>(), out _, out _), Is.False);
		}

		[Test]
		public void CensusGateEmitsOnChangeAndOnHeartbeatOnly()
		{
			var gate = new RmapCensusGate(2, 100);
			var a = RmapCensusGate.Mix(RmapCensusGate.SignatureSeed, 1);
			var b = RmapCensusGate.Mix(RmapCensusGate.SignatureSeed, 2);
			Assert.That(a, Is.Not.EqualTo(b));
			Assert.That(gate.ShouldEmit(0, a, 11), Is.True, "the first look is always a row");
			Assert.That(gate.ShouldEmit(0, a, 50), Is.False, "unchanged, inside the heartbeat");
			Assert.That(gate.ShouldEmit(0, b, 60), Is.True, "changed");
			Assert.That(gate.ShouldEmit(0, b, 159), Is.False);
			Assert.That(gate.ShouldEmit(0, b, 160), Is.True, "heartbeat");
			Assert.That(gate.ShouldEmit(1, a, 11), Is.True, "another region has its own history");
			Assert.That(gate.ShouldEmit(2, a, 11), Is.False, "out of range is quiet");
			Assert.That(gate.ShouldEmit(-1, a, 11), Is.False);
		}

		[Test]
		public void TheWriterIsObservationOnlyAndVisitsOneRegionPerTickAfterTickTen()
		{
			var source = RepoFile("OpenRA.Mods.Cameo.Dev/RmapLogWriterDev.cs");
			foreach (var forbidden in new[] { "IssueOrder", "QueueActivity", "AddFrameEndTask", "TraitInfo<", "BotRandom", "world.SharedRandom", "CancelActivity", ".Orders" })
				Assert.That(source, Does.Not.Contain(forbidden), forbidden);

			// F1 (Fable 633a84d7): the Cameo player actor has two ResourceMapBotModule instances; the single-instance lookups throw on more than one.
			foreach (var single in new[] { "TraitOrDefault<ResourceMapBotModule>", "Trait<ResourceMapBotModule>", "TraitOrDefault<McvExpansionManagerBotModule>", "Trait<McvExpansionManagerBotModule>" })
				Assert.That(source, Does.Not.Contain(single), single);

			Assert.That(source, Does.Contain("TraitsImplementing<ResourceMapBotModule>().FirstOrDefault(t => t.IsTraitEnabled())"));
			Assert.That(source, Does.Contain("TraitsImplementing<McvExpansionManagerBotModule>().FirstOrDefault(t => t.IsTraitEnabled())"));

			// One census region per tick, only after the excluded window; the omniscient pass lives in the census visit only.
			Assert.That(source, Does.Contain("if (tick > RmapLogRows.EarlyTick)"));
			Assert.That(source, Does.Contain("CensusVisit(tick);"));
			Assert.That(source.Split("FindActorsInCircle(").Length - 1, Is.EqualTo(1));
			Assert.That(source.Split("Omniscient(seat, indice, ref omniUnits, ref omniBases);").Length - 1, Is.EqualTo(1));
			Assert.That(source, Does.Contain("cursor.Next(regionCounts, out var seatIndex, out var region)"));

			// The readers of the engine members named in DESIGN_04 (C3).
			foreach (var member in new[] { "LastObservationStats", "GetKnowledge(region)", "AgeTicks(region, tick)", "Generation", "RememberedEnemyUnitCount",
				"RememberedEnemyBaseCount", "RememberedResourceCells", "ObservedCellCount", "ScanCellCount", "VisibleCellCount", "LastVisibleTick", "UnknownRegionPicks",
				"ObservationTiming", "PeakQueueDepth", "LostBeforeCapture", "OldestPendingAgeTicks", "Coalesced", "CellsSampled", "BudgetYields" })
				Assert.That(source, Does.Contain(member), member);

			// Eligibility and file naming as the sibling DEV writers.
			Assert.That(source, Does.Contain("AiMatchLogWriter.Eligible(w.Type, w.IsReplay, w.IsLoadingGameSave, Game.IsHost)"));
			Assert.That(source, Does.Contain("cameo-ai-rmap-{uid}.jsonl"));
			Assert.That(source, Does.Contain("AiMatchLogWriterDev.SeatKey(w, p)"), "the anonymous seat key, never a player name");
		}

		[Test]
		public void TheDevOverlayExistsInTheDevRulesAndNowhereElse()
		{
			var dev = RepoFile("mods/cameo/rules/dev/logging.yaml");
			Assert.That(dev, Does.Contain("\tRmapLogWriterDev:\n"));
			Assert.That(dev, Does.Contain("\tResourceMapBotModule:\n\t\tObservationTiming: true\n"));
			Assert.That(dev.IndexOf("RmapLogWriterDev:", StringComparison.Ordinal), Is.LessThan(dev.IndexOf("\nPlayer:\n", StringComparison.Ordinal)), "the writer is a World trait");
			Assert.That(dev.IndexOf("ObservationTiming: true", StringComparison.Ordinal), Is.GreaterThan(dev.IndexOf("\nPlayer:\n", StringComparison.Ordinal)), "the timing flag is on the Player actor");

			// No release rule or release manifest names either.
			var rules = RepoFile("mods/cameo/mod.yaml");
			Assert.That(rules, Does.Not.Contain("RmapLogWriterDev"));
			Assert.That(rules, Does.Not.Contain("ObservationTiming"));
			foreach (var file in new[] { "mods/cameo/ai/ai.yaml", "mods/cameo/rules/player.yaml", "mods/cameo/rules/world.yaml" })
			{
				if (!TryRepoFile(file, out var text))
					continue;

				Assert.That(text, Does.Not.Contain("RmapLogWriterDev"), file);
				Assert.That(text, Does.Not.Contain("ObservationTiming"), file);
			}
		}

		static bool TryRepoFile(string relative, out string text)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			text = null;
			if (dir == null || !File.Exists(Path.Combine(dir.FullName, relative)))
				return false;

			text = File.ReadAllText(Path.Combine(dir.FullName, relative));
			return true;
		}
	}
}
