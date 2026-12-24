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
	// ENGINEER-TRANSPORT-TIMING-01 (DEV only): the ENG-TRANSPORT-SCOPE-01 line and its counters exist only in DEV builds and skip the first ten ticks.
	[TestFixture]
	public sealed class EngineerTransportTiming01Test
	{
		static string[] Lines(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n").Split('\n');

		// Every line that contains one of the words must sit between "#if CAMEO_DEV_LOGGING" and its "#else" or "#endif".
		static void OnlyInDev(string file, params string[] words)
		{
			var dev = false;
			var hits = 0;
			foreach (var line in Lines(file))
			{
				var trimmed = line.Trim();
				if (trimmed == "#if CAMEO_DEV_LOGGING")
					dev = true;
				else if (trimmed == "#else" || trimmed == "#endif")
					dev = false;
				else if (words.Any(w => line.Contains(w, StringComparison.Ordinal)))
				{
					hits++;
					Assert.That(dev, Is.True, $"{file}: not DEV only: {trimmed}");
				}
			}

			Assert.That(hits, Is.GreaterThan(0), file);
		}

		[Test]
		public void ScopeLineAndCountersAreDevOnly()
		{
			OnlyInDev("mods/Fransbot/Traits/FransCaptureRequestScope.cs",
				"ENG-TRANSPORT-SCOPE-01", "Stopwatch", "openedAt", "nameSets", "nameAsks", "liveWalks", "liveAsks", "Label(", "Log.Write");
			OnlyInDev("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs", "captureScope.Label(");
		}

		[Test]
		public void LabelSkipsTheFirstTenTicksAndNeedsTelemetry()
		{
			var lines = Lines("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs");
			var at = Array.FindIndex(lines, l => l.Contains("captureScope.Label(player.InternalName, world.WorldTick);", StringComparison.Ordinal));
			Assert.That(at, Is.GreaterThan(0));
			Assert.That(lines[at - 1].Trim(), Is.EqualTo("if (world != null && world.WorldTick > 10 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))"));
			Assert.That(lines.Count(l => l.Contains("captureScope.Label(", StringComparison.Ordinal)), Is.EqualTo(1));
		}
	}
}
