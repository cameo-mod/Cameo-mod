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
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-HANDOFF-CRAFT-TIMING-01 (DEV only): the ENG-COMMIT-STAGE-01 line and its counters exist only in DEV builds and skip the first ten ticks.
	[TestFixture]
	public sealed class EngineerHandoffCraftTiming01Test
	{
		const string Row = "mods/Fransbot/Traits/FransTransportCommanderBotModule.cs";

		static string[] Lines(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n").Split('\n');

		[Test]
		public void LineAndCounterAreDevOnly()
		{
			var dev = false;
			var hits = 0;
			foreach (var line in Lines(Row))
			{
				var trimmed = line.Trim();
				if (trimmed == "#if CAMEO_DEV_LOGGING")
					dev = true;
				else if (trimmed == "#else" || trimmed == "#endif")
					dev = false;
				else if (new[] { "ENG-COMMIT-STAGE-01", "captureStageDev", "captureStageLineTick", "CaptureNoteWaitDev", "CaptureStageLineDev" }.Any(w => line.Contains(w, StringComparison.Ordinal)))
				{
					hits++;
					Assert.That(dev, Is.True, $"not DEV only: {trimmed}");
				}
			}

			Assert.That(hits, Is.GreaterThan(3));
		}

		[Test]
		public void LineSkipsTheFirstTenTicksAndNeedsTelemetry()
		{
			var lines = Lines(Row);
			var at = Array.FindIndex(lines, l => l.Contains("ENG-COMMIT-STAGE-01 seat=", StringComparison.Ordinal));
			Assert.That(at, Is.GreaterThan(0));
			var gate = Array.FindIndex(lines, l => l.Contains("if (world.WorldTick <= 10 || world.WorldTick - captureStageLineTick < 250 || s.Sum() == 0 || !OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))", StringComparison.Ordinal));
			Assert.That(gate, Is.GreaterThan(0));
			Assert.That(gate, Is.LessThan(at));
		}
	}
}
