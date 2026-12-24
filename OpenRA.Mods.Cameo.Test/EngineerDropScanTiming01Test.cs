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
	// ENGINEER-DROP-SCAN-TIMING-01 (DEV only): the ENG-DROP-SCAN-SKIP-01 line and its counter exist only in DEV builds; the release test is unchanged.
	[TestFixture]
	public sealed class EngineerDropScanTiming01Test
	{
		static string[] Lines(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n").Split('\n');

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
		public void SkipLineAndCounterAreDevOnly()
		{
			OnlyInDev("mods/Cameo/Traits/BotModules/EngineerBotModule.DropScanCost01.cs", "ENG-DROP-SCAN-SKIP-01", "dropScanHeldVisits", "DropScanHeldDev(", "Log.Write");
			OnlyInDev("mods/Cameo/Traits/BotModules/EngineerBotModule.cs", "DropScanHeldDev(");
		}

		[Test]
		public void ReleaseKeepsTheSameTestInTheElseBranch()
		{
			var lines = Lines("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var dev = Array.FindIndex(lines, l => l.Contains("if (DropScanHeldDev(dropScanMemo.Reopened(world.WorldTick, dropScanSign, DropRunActive())))", StringComparison.Ordinal));
			Assert.That(dev, Is.GreaterThan(0));
			Assert.That(lines[dev + 2].Trim(), Is.EqualTo("#else"));
			Assert.That(lines[dev + 3].Trim(), Is.EqualTo("if (dropScanMemo.Holds(world.WorldTick, dropScanSign, DropRunActive()))"));
			Assert.That(lines[dev + 5].Trim(), Is.EqualTo("#endif"));
			Assert.That(string.Join("\n", Lines("mods/Cameo/Traits/BotModules/EngineerBotModule.DropScanCost01.cs")), Does.Contain("world.WorldTick > 10 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world)"));
		}
	}
}
