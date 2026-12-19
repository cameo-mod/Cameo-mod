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
using System.Collections.Generic;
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
