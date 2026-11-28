#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TEAM-CLUSTER-01 early slice tc_need_cap: the pure cap of a team wave by the need of its target. No wiring yet.
	[TestFixture]
	public class WaveNeedCapTest
	{
		[Test]
		public void TheCapIsNeedTimesMarginAndNeverUnderTheBar()
		{
			Assert.That(WaveNeedCap.Cap(1000, 1250, 0), Is.EqualTo(1250));
			Assert.That(WaveNeedCap.Cap(1001, 1250, 0), Is.EqualTo(1252), "rounded up");
			Assert.That(WaveNeedCap.Cap(1000, 1250, 4000), Is.EqualTo(5000), "a need below the bar: the bar times the margin");
			Assert.That(WaveNeedCap.Cap(0, 1250, 60), Is.EqualTo(75), "an unknown need: the bar times the margin");
			Assert.That(WaveNeedCap.Cap(0, 1250, 0), Is.EqualTo(0), "neither known: not capped");
			Assert.That(WaveNeedCap.Cap(1000, 100, 0), Is.EqualTo(800), "the margin is clamped");
			Assert.That(WaveNeedCap.Cap(0, 100, 60), Is.EqualTo(60), "a margin under 1 never undershoots the bar");
			Assert.That(WaveNeedCap.Cap(1000, 9000, 0), Is.EqualTo(3000));
		}

		[Test]
		public void TheNearestFillTheCapAndTheRestStaysHome()
		{
			// Need 100: pools 70, 50, 40 in order of travel time send 70, 30 and nothing.
			var allot = WaveNeedCap.Allot([("a", 70, 100), ("b", 50, 200), ("c", 40, 300)], 100);
			Assert.That(allot, Is.EqualTo(new long[] { 70, 30, 0 }));
		}

		[Test]
		public void TheResultDoesNotDependOnTheOrderOfTheList()
		{
			var allot = WaveNeedCap.Allot([("c", 40, 300), ("b", 50, 200), ("a", 70, 100)], 100);
			Assert.That(allot, Is.EqualTo(new long[] { 0, 30, 70 }));

			// Equal travel time: by key.
			var tie = WaveNeedCap.Allot([("b", 60, 100), ("a", 60, 100)], 90);
			Assert.That(tie, Is.EqualTo(new long[] { 30, 60 }));
		}

		[Test]
		public void AnUnknownNeedIsCappedByTheBar()
		{
			// Orchestrator pin: need unknown, bar 60 -> cap 75; pools 70 / 50 / 40 -> 70 / 5 / 0.
			var capped = WaveNeedCap.Allot([("a", 70, 100), ("b", 50, 200), ("c", 40, 300)], WaveNeedCap.Cap(0, 1250, 60));
			Assert.That(capped, Is.EqualTo(new long[] { 70, 5, 0 }));

			// No cap at all (no need, no bar): every whole pool, as before.
			var allot = WaveNeedCap.Allot([("a", 70, 100), ("b", 50, 200), ("c", -5, 300)], 0);
			Assert.That(allot, Is.EqualTo(new long[] { 70, 50, 0 }));
		}

		[Test]
		public void ACapAboveTheTeamSendsEverything()
		{
			var allot = WaveNeedCap.Allot([("a", 70, 100), ("b", 50, 200)], 1000);
			Assert.That(allot, Is.EqualTo(new long[] { 70, 50 }));
		}

		[Test]
		public void TenArmiesNoLongerBecomeOneBlob()
		{
			// The Hexodus case: ten members with 5000 each against a target that needs 8000 at a margin of 1250.
			var members = new (string, long, int)[10];
			for (var i = 0; i < 10; i++)
				members[i] = ("bot" + i, 5000, 100 * (i + 1));

			var allot = WaveNeedCap.Allot(members, WaveNeedCap.Cap(8000, 1250, 6000));
			long sum = 0;
			foreach (var a in allot)
				sum += a;

			Assert.That(sum, Is.EqualTo(10000));
			Assert.That(allot[0] == 5000 && allot[1] == 5000 && allot[2] == 0, Is.True, "the two nearest go, eight armies stay home");
		}
	}
}
