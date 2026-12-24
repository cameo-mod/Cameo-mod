#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// POWER-CENSUS-TIMING-02: the census timer's behaviour, driven by injected durations and ticks (no wall clock).
	[TestFixture]
	public sealed class PowerCensusTiming02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void CensusRecorderBoundariesOffToOnAndCapAreProvenByBehaviour()
		{
			// Whole microseconds: 4999.9 us truncates to 4999 (not a spike); exactly 5000 us is a spike.
			Assert.That(PowerCensusRecorder.ToMicroseconds(49999, 10000000), Is.EqualTo(4999));
			Assert.That(PowerCensusRecorder.ToMicroseconds(50000, 10000000), Is.EqualTo(5000));
			Assert.That(PowerCensusRecorder.ToMicroseconds(4999, 1000000), Is.EqualTo(4999));

			// 4999 us at tick 11: measured, not a spike. 5000 us at tick 11: spike, emitted.
			var threshold = new PowerCensusRecorder();
			Assert.That(threshold.Record(4999, 11, true), Is.False);
			Assert.That(threshold.Spikes, Is.EqualTo(0));
			Assert.That(threshold.Record(5000, 11, true), Is.True);
			Assert.That(threshold.Spikes, Is.EqualTo(1));
			Assert.That(threshold.Emitted, Is.EqualTo(1));

			// Tick 10 is never measured: neither a call nor unmeasured, with telemetry on or off.
			var tick10 = new PowerCensusRecorder();
			Assert.That(tick10.Record(9000, 10, true), Is.False);
			Assert.That(tick10.Record(9000, 10, false), Is.False);
			Assert.That(tick10.Calls, Is.EqualTo(0));
			Assert.That(tick10.Unmeasured, Is.EqualTo(0));

			// OFF then ON: OFF spikes count as unmeasured and never use the cap; the first ON spike is emitted.
			var offThenOn = new PowerCensusRecorder();
			for (var i = 0; i < PowerCensusRecorder.LineCap; i++)
				Assert.That(offThenOn.Record(9000, 11, false), Is.False);
			Assert.That(offThenOn.Unmeasured, Is.EqualTo(PowerCensusRecorder.LineCap));
			Assert.That(offThenOn.Emitted, Is.EqualTo(0));
			Assert.That(offThenOn.Record(9000, 11, true), Is.True);
			Assert.That(offThenOn.Emitted, Is.EqualTo(1));
			Assert.That(offThenOn.CapHit, Is.False);

			// Cap: ON spikes past the cap are counted but not emitted, and the cap-hit flag is set.
			var cap = new PowerCensusRecorder();
			for (var i = 0; i < PowerCensusRecorder.LineCap; i++)
				Assert.That(cap.Record(5000, 11, true), Is.True);
			Assert.That(cap.Record(5000, 11, true), Is.False);
			Assert.That(cap.CapHit, Is.True);
			Assert.That(cap.Spikes, Is.EqualTo(PowerCensusRecorder.LineCap + 1));
			Assert.That(cap.Emitted, Is.EqualTo(PowerCensusRecorder.LineCap));

			// The summary line is exact for a known state.
			var summary = new PowerCensusRecorder();
			summary.Record(4999, 11, true);
			summary.Record(5000, 11, true);
			Assert.That(summary.SummaryLine("G1", 2), Is.EqualTo("PWR-CENSUS-01-SUMMARY player=2 game=G1 calls=2 unmeasured=0 max_us=5000 spikes=1 emitted=1 cap_hit=0"));

			// Source shape only, not behaviour: the DEV wrapper calls the body once in each branch.
			var hf = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.PowerHardFloor.cs");
			Assert.That(Regex.Matches(hf, Regex.Escape("RefreshHardFloorCensusBody();")).Count, Is.EqualTo(2));
		}
	}
}
