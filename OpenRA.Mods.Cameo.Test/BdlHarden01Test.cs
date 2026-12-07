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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// BDL-HARDEN-01/02: the decision log stays pure and bounded. A missing resource provider writes no resource fields (absent, not 0),
	/// a disabled module clears its window counters, a dump's time is recorded once (a "dump" row, not every row), every tick has its
	/// tick record, and game over writes the cached snapshot of every module (no new dumps) plus the list of modules without one.
	/// </summary>
	[TestFixture]
	public sealed class BdlHarden01Test
	{
		static string LogSource() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/ModularBot.DecisionLog.cs")).Replace("\r\n", "\n");

		sealed class RowSource : IBotDecisionSource
		{
			readonly string id;
			readonly int rows;

			public RowSource(string id, int rows = 1)
			{
				this.id = id;
				this.rows = rows;
			}

			public int StateCalls { get; private set; }
			public string ModuleId => id;
			public void DescribeSwitches(IBotDecisionSink sink, int tick) { }

			public void DescribeState(IBotDecisionSink sink, int tick)
			{
				StateCalls++;
				for (var i = 0; i < rows; i++)
					sink.Commit(BotDecisionLine.Begin("state", tick, id).Int("x", i));
			}
		}

		static BotDecisionLogSink NewSink(List<string> batches) =>
			new BotDecisionLogSink(b => { batches.Add(b); return true; }, () => { });

		static string[] Lines(List<string> batches) =>
			string.Concat(batches).Split('\n', StringSplitOptions.RemoveEmptyEntries);

		[Test]
		public void AMissingResourceProviderWritesNoResourceFields()
		{
			var text = LogSource();
			Assert.That(text, Does.Contain("if (moduleLogResources != null)"));
			Assert.That(text, Does.Not.Contain("moduleLogResources?.Cash ?? 0"));
			Assert.That(text, Does.Not.Contain("moduleLogResources?.Earned ?? 0"));
		}

		[Test]
		public void ADisabledModuleClearsItsWindowCounters()
		{
			var text = LogSource();
			Assert.That(text, Does.Contain("The window ends here too"));
			Assert.That(text, Does.Contain("ordersByIssuer.Remove(label, out _);"));
		}

		[Test]
		public void TheDumpTimeIsRecordedOnceNotPerRow()
		{
			var batches = new List<string>();
			var sink = NewSink(batches);
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			sink.Register(new RowSource("fake", rows: 3));
			sink.Tick(300, _ => { });
			var lines = Lines(batches);
			var state = lines.Where(l => l.Contains("\"kind\":\"state\"")).ToList();
			Assert.That(state, Has.Count.EqualTo(3));
			Assert.That(state.All(l => l.Contains("\"dump_id\":")), Is.True);
			Assert.That(state.Any(l => l.Contains("\"dump_us\":")), Is.False);
			var dump = lines.Single(l => l.Contains("\"kind\":\"dump\"") && l.Contains("\"module\":\"fake\"") && l.Contains("\"t\":300,"));
			Assert.That(dump, Does.Contain("\"dump_us\":"));
			Assert.That(dump, Does.Contain("\"rows\":3"));
		}

		[Test]
		public void EveryTickWritesItsTickRecord()
		{
			var batches = new List<string>();
			var sink = NewSink(batches);
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			sink.Tick(2, _ => { });
			sink.Tick(3, _ => { });
			var tick = Lines(batches).Where(l => l.Contains("\"kind\":\"tick\"")).ToList();
			Assert.That(tick, Has.Count.EqualTo(3));
			Assert.That(tick.All(l => l.Contains("\"sink_tick_us\":")), Is.True);
			Assert.That(tick.All(l => l.Contains("\"serialization_us\":")), Is.True);
			Assert.That(tick.All(l => l.Contains("\"flush_us\":")), Is.True);
		}

		[Test]
		public void TheFinalSnapshotCoversEveryCachedModuleWithoutNewDumps()
		{
			var batches = new List<string>();
			var sink = NewSink(batches);
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			var sources = new[] { "a", "b", "c", "d", "e", "f" }.Select(id => new RowSource(id)).ToArray();
			foreach (var source in sources)
				sink.Register(source);

			// Module i dumps at tick 300 + i (the spread), so all six have a cached snapshot.
			for (var i = 0; i < sources.Length; i++)
				sink.Tick(300 + i, _ => { });
			var callsBefore = sources.Sum(s => s.StateCalls);

			sink.Finish(310, "game_over");

			Assert.That(sources.Sum(s => s.StateCalls), Is.EqualTo(callsBefore), "game over makes no new dumps");
			var lines = Lines(batches);
			Assert.That(lines.Count(l => l.Contains("\"kind\":\"state\"")), Is.EqualTo(sources.Length * 2), "one periodic and one cached row per module");
			var snapshot = lines.Single(l => l.Contains("\"kind\":\"final_snapshot\""));
			Assert.That(snapshot, Does.Contain("\"cached\":6"));
			Assert.That(snapshot, Does.Contain("\"skipped\":0"));
			Assert.That(snapshot, Does.Contain("\"skipped_modules\":\"\""));
			Assert.That(snapshot, Does.Contain("\"final_dump_us\":"));
			var markers = lines.Where(l => l.Contains("\"kind\":\"final_state\"")).ToList();
			Assert.That(markers, Has.Count.EqualTo(6), "each copied snapshot is marked as a copy");
			Assert.That(markers.All(l => l.Contains("\"state_tick\":") && l.Contains("\"dump_id\":")), Is.True);
			var end = lines.Single(l => l.Contains("\"kind\":\"end\""));
			Assert.That(end, Does.Contain("\"finish_states_cached\":6"));
			Assert.That(end, Does.Contain("\"finish_states_skipped\":0"));
		}

		[Test]
		public void SerializationTimeCountsOnlyTheLinesSincePreviousTickRecord()
		{
			var batches = new List<string>();
			var sink = NewSink(batches);
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			sink.Tick(2, _ => { });
			for (var i = 0; i < 20000; i++)
				sink.Commit(BotDecisionLine.Begin("decision", 3, "m").Int("i", i));
			sink.Tick(3, _ => { });
			sink.Tick(4, _ => { });
			var tick = Lines(batches).Where(l => l.Contains("\"kind\":\"tick\"")).ToList();
			Assert.That(tick, Has.Count.EqualTo(4));
			Assert.That(tick[1], Does.Contain("\"serialization_us\":0"), "nothing committed between tick 1 and tick 2");
			var busy = System.Text.RegularExpressions.Regex.Match(tick[2], "\"serialization_us\":(\\d+)").Groups[1].Value;
			Assert.That(long.Parse(busy), Is.GreaterThan(0), "the 20000 lines committed between tick 2 and tick 3 are timed");
			Assert.That(tick[3], Does.Contain("\"serialization_us\":0"), "the count restarts after each tick record");
		}

		[Test]
		public void AModuleWithoutACachedSnapshotIsListedAsSkipped()
		{
			var batches = new List<string>();
			var sink = NewSink(batches);
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			sink.Register(new RowSource("m0"));
			sink.Register(new RowSource("m1"));
			sink.Register(new RowSource("m2"));

			sink.Tick(300, _ => { }); // only m0 (phase 0) has dumped
			sink.Finish(301, "game_over");

			var lines = Lines(batches);
			var snapshot = lines.Single(l => l.Contains("\"kind\":\"final_snapshot\""));
			Assert.That(snapshot, Does.Contain("\"cached\":1"));
			Assert.That(snapshot, Does.Contain("\"skipped\":2"));
			Assert.That(snapshot, Does.Contain("\"skipped_modules\":\"m1,m2\""));
			var end = lines.Single(l => l.Contains("\"kind\":\"end\""));
			Assert.That(end, Does.Contain("\"finish_states_skipped\":2"));
		}
	}
}
