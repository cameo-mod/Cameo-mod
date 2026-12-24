#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT_ARMY_ESTIMATE E1-c, first half (design a6f14862 section 6; addendum 03 item 3): the row cadence, the new row fields, the knobs row and the DEV pass timer.
	[TestFixture]
	public class EstimateRowCadenceTest
	{
		const string Host = "mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs";
		const string Seam = "mods/Cameo/Traits/BotModules/BotFogMemory.EstimateSeam.cs";
		const string Dev = "mods/Cameo/Traits/BotModules/BotFogMemory.EstimateDev.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheFirstRowIsRegularAndThenOneFollowsEvery750Ticks()
		{
			var cadence = new EstimateRowCadence();
			var last = default(EstimateRowCadence.Last);
			Assert.That(cadence.Decide(ref last, 100, 1000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.Regular), "the first pass writes");
			Assert.That(cadence.Decide(ref last, 250, 1000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.None));
			Assert.That(cadence.Decide(ref last, 849, 1000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.None), "749 ticks after the row");
			Assert.That(cadence.Decide(ref last, 850, 1000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.Regular), "750 ticks after the row");
			Assert.That(last.Tick, Is.EqualTo(850));
			Assert.That(cadence.RowsCapped, Is.EqualTo(0));
		}

		[Test]
		public void AMoveIsMoreThanATenthOfTheLastRowsValue()
		{
			Assert.That(EstimateRowCadence.Moved(1000, 1100), Is.False, "exactly a tenth is not more than a tenth");
			Assert.That(EstimateRowCadence.Moved(1000, 1101), Is.True);
			Assert.That(EstimateRowCadence.Moved(1000, 900), Is.False);
			Assert.That(EstimateRowCadence.Moved(1000, 899), Is.True);
			Assert.That(EstimateRowCadence.Moved(0, 0), Is.False);
			Assert.That(EstimateRowCadence.Moved(0, 1), Is.True, "from nothing, anything is a move");
			Assert.That(EstimateRowCadence.Moved(long.MaxValue, 0), Is.True, "a saturated value does not overflow");
		}

		[Test]
		public void AChangeRowIsWrittenAtOnceForEachOfTheThreeNumbers()
		{
			var cadence = new EstimateRowCadence();
			var last = default(EstimateRowCadence.Last);
			cadence.Decide(ref last, 0, 1000, 1000, 1000);
			Assert.That(cadence.Decide(ref last, 150, 1101, 1000, 1000), Is.EqualTo(EstimateRowCadence.Verdict.Change), "located");
			Assert.That(cadence.Decide(ref last, 300, 1101, 800, 1000), Is.EqualTo(EstimateRowCadence.Verdict.Change), "unlocated");
			Assert.That(cadence.Decide(ref last, 450, 1101, 800, 1200), Is.EqualTo(EstimateRowCadence.Verdict.Change), "unseen");
			Assert.That(cadence.Decide(ref last, 600, 1101, 800, 1200), Is.EqualTo(EstimateRowCadence.Verdict.None), "nothing moved since the last row");
			Assert.That((last.Tick, last.Located, last.Unlocated, last.Unseen), Is.EqualTo((450, 1101L, 800L, 1200L)), "a change row is the new reference");
		}

		[Test]
		public void ChangeRowsAreCappedPerBotAndACappedRowIsCountedAndTriedAgain()
		{
			var cadence = new EstimateRowCadence();
			var enemies = new EstimateRowCadence.Last[6];
			for (var i = 0; i < enemies.Length; i++)
				Assert.That(cadence.Decide(ref enemies[i], 0, 1000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.Regular), "regular rows are never capped");

			var written = 0;
			for (var i = 0; i < enemies.Length; i++)
				if (cadence.Decide(ref enemies[i], 150, 2000, 0, 0) == EstimateRowCadence.Verdict.Change)
					written++;

			Assert.That(written, Is.EqualTo(EstimateRowCadence.ChangeRowsPerWindow));
			Assert.That(cadence.RowsCapped, Is.EqualTo(2));
			Assert.That(enemies[5].Located, Is.EqualTo(1000), "a capped row is not the new reference");

			// Tried again inside the same window: still held, and counted once (Workhorse N1 on 119cef7b).
			Assert.That(cadence.Decide(ref enemies[5], 200, 2000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.None));
			Assert.That(cadence.Decide(ref enemies[5], 250, 2000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.None));
			Assert.That(cadence.RowsCapped, Is.EqualTo(2), "a held change counts once");
			Assert.That(enemies[5].Held, Is.True);

			// The next window: the two held back are still a move against their last row, so they are written now.
			Assert.That(cadence.Decide(ref enemies[4], 300, 2000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.Change));
			Assert.That(cadence.Decide(ref enemies[5], 300, 2000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.Change));
			Assert.That(cadence.Decide(ref enemies[0], 300, 2000, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.None), "written at 150, not moved since");
			Assert.That(cadence.RowsCapped, Is.EqualTo(2), "the count is for the whole game");
			Assert.That(enemies[5].Held, Is.False, "written: no longer held");
		}

		[Test]
		public void EnemyParityAndOutmatchShareFourChangesAndRetryOncePerHeldRow()
		{
			var rows = new EstimateRowCadence();
			var enemy = default(EstimateRowCadence.Last);
			bool parity = false, compare = false, decision = false;
			Assert.That(rows.Decide(ref enemy, 0, 100, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.Regular));
			Assert.That(rows.Decide(ref enemy, 50, 200, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.Change));
			Assert.That(rows.Admit(50, false, ref parity), Is.True);
			Assert.That(rows.Admit(50, false, ref compare), Is.True);
			Assert.That(rows.Admit(50, false, ref decision), Is.True);
			Assert.That(rows.Admit(100, false, ref compare), Is.False);
			Assert.That(rows.Admit(150, false, ref compare), Is.False);
			Assert.That(rows.Decide(ref enemy, 150, 400, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.None));
			Assert.That(rows.Admit(199, true, ref parity), Is.True);
			Assert.That(rows.RowsCapped, Is.EqualTo(2));
			Assert.That(rows.Admit(200, false, ref compare), Is.True);
			Assert.That(compare, Is.False);
			Assert.That(rows.Decide(ref enemy, 200, 400, 0, 0), Is.EqualTo(EstimateRowCadence.Verdict.Change));
		}

		[Test]
		public void ALateFirstPassIsARestart()
		{
			Assert.That(EstimateRestart.Late(0, 150), Is.False);
			Assert.That(EstimateRestart.Late(300, 150), Is.False, "a new game passes every enemy within the first two intervals");
			Assert.That(EstimateRestart.Late(301, 150), Is.True);
			Assert.That(EstimateRestart.Late(5, 0), Is.True, "a bad interval counts as 1");
		}

		[Test]
		public void TheRowCarriesTheNewFieldsAndIsWrittenOnlyOnAVerdict()
		{
			var host = Source(Host);
			var row = host.Substring(host.IndexOf("void WriteEstimateRow(", StringComparison.Ordinal));
			Assert.That(row, Does.Contain("var verdict = estimateRows.Decide(ref state.Row, tick, located, snapshot.Unlocated, snapshot.Unseen);\n\t\t\tif (verdict != EstimateRowCadence.Verdict.None)"));
			foreach (var field in new[]
			{
				".Str(\"why\", verdict == EstimateRowCadence.Verdict.Regular ? \"regular\" : \"change\")",
				".Long(\"estimate\", EnemyEstimateFrame.SatAdd(located, EnemyEstimateFrame.SatAdd(snapshot.Unlocated, snapshot.Unseen)))",
				".Str(\"income_prior\", \"yaml\")",
				".Str(\"dist\", \"line\")",
				".Int(\"restart\", first && EstimateRestart.Late(state.CreatedTick, info.SnapshotInterval) ? 1 : 0)",
				".Long(\"pass_us\", estimatePassUs)",
				".Long(\"scope_us\", estimateScopeUs)",
				".Int(\"pass_records\", estimatePassRecords)",
				".Int(\"rows_capped\", estimateRows.RowsCapped)",
			})
			{
				Assert.That(row, Does.Contain(field), field);
			}

			Assert.That(host, Does.Contain("new EstimateState { Core = new EnemyArmyEstimateCore(), CreatedTick = viewer.World.WorldTick }"));
			Assert.That(host, Does.Contain("long estimatePassUs = -1;"), "a release build reports -1: it has no timer");
		}

		[Test]
		public void TheTimerTheCountersAndTheKnobLogExistOnlyInDevBuilds()
		{
			var dev = Source(Dev);
			Assert.That(dev, Does.Contain("\n#if CAMEO_DEV_LOGGING\nusing System;"), "the whole file is DEV only");
			Assert.That(dev.TrimEnd().EndsWith("}\n#endif", StringComparison.Ordinal), Is.True);
			Assert.That(Regex.Matches(dev, @"EnemyEstimateKnobs\.\w+").Count, Is.EqualTo(11), "the knobs row lists every registered knob once");
			Assert.That(dev, Does.Contain("if (estimateKnobsRowWritten || estimateKnobLog.Count < EstimateKnobOrder.Length)\n\t\t\t\treturn;"), "once per game, and only with all values read");
			Assert.That(dev, Does.Contain("if (scopeUs >= 5000 && estimatePassTick > 10)"), "the spike count reads the whole scope and skips ticks 0 to 10 (PERF rule)");
			Assert.That(dev, Does.Contain("var us = EstimatePassMath.Microseconds(estimatePassPartTicks - estimatePassRowTicks, Stopwatch.Frequency);"), "pass_us is the estimate's own parts without the DEV rows");
			Assert.That(dev, Does.Contain("if (estimatePasses > 3 && bytes > 0)"), "allocation counts after the third pass");

			// Every call into the DEV file sits between #if CAMEO_DEV_LOGGING and #endif.
			foreach (var (file, call) in new[]
			{
				(Host, "EstimateKnobNote(key, prior, value);"), (Host, "EstimateRowTimerStart();"), (Host, "WriteEstimateKnobsRow(sink, tick);"), (Host, "EstimateRowTimerStop();"),
				(Seam, "EstimatePassTimerStart(tick);"), (Seam, "EstimatePassTimerStop();"),
			})
			{
				var text = Source(file);
				var at = text.IndexOf(call, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(0), call);
				Assert.That(text.LastIndexOf("#if CAMEO_DEV_LOGGING", at, StringComparison.Ordinal), Is.GreaterThan(text.LastIndexOf("#endif", at, StringComparison.Ordinal)), call + " is inside a DEV block");
				Assert.That(text.IndexOf(call, at + 1, StringComparison.Ordinal), Is.EqualTo(-1), call + " is called once");
			}

			// The per-record calls inside Observe are counted, not timed (Workhorse on 119cef7b): one note in each, inside a DEV block.
			var hostText = Source(Host);
			Assert.That(Regex.Matches(hostText, @"EstimateRecordNote\(\);").Count, Is.EqualTo(2));
			foreach (Match note in Regex.Matches(hostText, @"EstimateRecordNote\(\);"))
				Assert.That(hostText.LastIndexOf("#if CAMEO_DEV_LOGGING", note.Index, StringComparison.Ordinal), Is.GreaterThan(hostText.LastIndexOf("#endif", note.Index, StringComparison.Ordinal)));

			// The part timer: every start has its stop, and every call is inside a DEV block (four parts: frame begin and frame end in the seam, pass begin and advance in the host).
			foreach (var file in new[] { Host, Seam })
			{
				var text = Source(file);
				Assert.That(Regex.Matches(text, @"EstimatePartStart\(\);").Count, Is.EqualTo(2), file);
				Assert.That(Regex.Matches(text, @"EstimatePartStop\(\);").Count, Is.EqualTo(2), file);
				foreach (Match call in Regex.Matches(text, @"EstimatePart(Start|Stop)\(\);"))
					Assert.That(text.LastIndexOf("#if CAMEO_DEV_LOGGING", call.Index, StringComparison.Ordinal), Is.GreaterThan(text.LastIndexOf("#endif", call.Index, StringComparison.Ordinal)), file);
			}
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void PassTimeIsWholeMicroseconds()
		{
			Assert.That(EstimatePassMath.Microseconds(2500, 10000000), Is.EqualTo(250));
			Assert.That(EstimatePassMath.Microseconds(0, 10000000), Is.EqualTo(0));
			Assert.That(EstimatePassMath.Microseconds(-5, 10000000), Is.EqualTo(0), "the row time taken out can never make a pass negative");
			Assert.That(EstimatePassMath.Microseconds(5, 0), Is.EqualTo(0));
		}
#endif
	}
}
