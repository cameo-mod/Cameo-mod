#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Text.Json;
using NUnit.Framework;
using static OpenRA.Mods.CA.Traits.ArmyActivationGate;

namespace OpenRA.Mods.Cameo.Test
{
	// Offline A1 harness. Use the final cumulative army_coverage row for each seat,
	// independent eligible visits from the builder capture and complete world-tick
	// totals from the perf runner. Missing or throttled tails fail reconciliation.
	// Run separately for every approved 1v1 and 6v6 capture. No gameplay reader.
	public static class ArmyActivationCapture
	{
		// One complete decision-log JSONL stream plus the matching runner timeline.
		public static bool AcceptLog(IEnumerable<string> lines, int expectedSeats, IReadOnlyList<Tick> worldTicks, int lastTick)
		{
			var totals = new Dictionary<int, (long, long)>();
			var visits = new Dictionary<int, long>();
			long sequence = 0;
			var header = false;
			var end = false;
			try
			{
				foreach (var line in lines)
				{
					using var doc = JsonDocument.Parse(line);
					var row = doc.RootElement;
					var kind = row.GetProperty("kind").GetString();
					if (end || row.GetProperty("seq").GetInt64() != ++sequence || kind is "error" or "gap")
						return false;
					if (kind == "header")
					{
						if (header)
							return false;
						header = true;
					}
					else if (kind == "end")
					{
						if (row.GetProperty("refused_lines_total").GetInt64() != 0 ||
							row.GetProperty("t").GetInt32() != lastTick)
							return false;
						end = true;
					}
					else if (kind == "decision" && row.GetProperty("module").GetString() == "unit_builder" &&
						row.TryGetProperty("topic", out var topic))
					{
						var name = topic.GetString();
						if (name != "army_visits" && name != "army_coverage")
							continue;
						var seat = row.GetProperty("seat").GetInt32();
						if (seat < 0 || totals.ContainsKey(seat))
							return false;
						if (name == "army_visits")
						{
							var count = row.GetProperty("visits").GetInt64();
							var empty = row.GetProperty("verified_empty").GetInt64();
							if (empty < 0 || empty > count || !visits.TryAdd(seat, count - empty))
								return false;
						}
						else if (row.TryGetProperty("final", out var final) && final.GetBoolean())
							totals.Add(seat, (row.GetProperty("ranked").GetInt64(), row.GetProperty("eligible").GetInt64()));
					}
				}
			}
			catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
			{
				return false;
			}

			return header && end && Accept(totals, visits, expectedSeats, worldTicks, lastTick);
		}

		public static bool Accept(IReadOnlyDictionary<int, (long Ranked, long Eligible)> finalRows,
			IReadOnlyDictionary<int, long> independentVisits, int expectedSeats, IReadOnlyList<Tick> worldTicks, int lastTick)
		{
			if (finalRows == null || independentVisits == null || finalRows.Count != expectedSeats ||
				independentVisits.Count != expectedSeats)
				return false;

			var seats = new List<Coverage>(expectedSeats);
			foreach (var pair in independentVisits)
			{
				if (!finalRows.TryGetValue(pair.Key, out var row))
					return false;
				seats.Add(new Coverage(row.Ranked, row.Eligible, pair.Value));
			}

			return Pass(seats, expectedSeats, worldTicks, lastTick);
		}
	}

	[TestFixture]
	public sealed class ArmyActivationCaptureTest
	{
		[Test]
		public void ThrottledTailRequiresTheTerminalCounters()
		{
			string[] rows =
			[
				"""{"kind":"header","seq":1}""",
				"""{"kind":"decision","module":"unit_builder","topic":"army_coverage","seat":7,"ranked":95,"eligible":96,"seq":2}""",
				"""{"kind":"decision","module":"unit_builder","topic":"army_visits","seat":7,"visits":102,"verified_empty":2,"seq":3}""",
				"""{"kind":"decision","module":"unit_builder","topic":"army_coverage","seat":7,"ranked":95,"eligible":100,"final":true,"seq":4}""",
				"""{"kind":"end","t":11,"refused_lines_total":0,"seq":5}"""
			];
			Tick[] ticks = [new(11, 25000, 4000000, 100000, true, true, 0)];
			Assert.That(ArmyActivationCapture.AcceptLog(rows, 1, ticks, 11), Is.True);
			Assert.That(ArmyActivationCapture.AcceptLog(rows[..^1], 1, ticks, 11), Is.False);
			rows[3] = rows[3].Replace("100", "99");
			Assert.That(ArmyActivationCapture.AcceptLog(rows, 1, ticks, 11), Is.False);
			rows[3] = rows[3].Replace("true", "false");
			Assert.That(ArmyActivationCapture.AcceptLog(rows, 1, ticks, 11), Is.False);
		}

		[Test]
		public void WrongSeatOrThrottledTailBlocksAcceptance()
		{
			var rows = new Dictionary<int, (long, long)> { [7] = (95, 100) };
			var visits = new Dictionary<int, long> { [7] = 100 };
			Tick[] ticks = [new(11, 25000, 4000000, 100000, true, true, 0)];
			Assert.That(ArmyActivationCapture.Accept(rows, visits, 1, ticks, 11), Is.True);
			visits[7]++;
			Assert.That(ArmyActivationCapture.Accept(rows, visits, 1, ticks, 11), Is.False);
			visits.Clear();
			visits.Add(8, 100);
			Assert.That(ArmyActivationCapture.Accept(rows, visits, 1, ticks, 11), Is.False);
		}
	}
}
#endif
