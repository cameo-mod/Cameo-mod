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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PartingHeartbeatPinTest
	{
		[Test]
		public void ShippedHeartbeatsFit()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null);
			var root = dir.FullName;
			var yaml = File.ReadAllText(Path.Combine(root, "mods/cameo/ai/ai.yaml"));
			Assert.That(BotLeaseTable<int>.PartingLimit, Is.EqualTo(3200));
			Assert.That(yaml, Does.Not.Match(@"(?m)^\s*StrictParting:\s*true"));

			void Pin(string project, string path, string field, int prior, bool scan)
			{
				var source = File.ReadAllText(Path.Combine(root, "OpenRA.Mods." + project, "Traits", path + ".cs"));
				Assert.That(source, Does.Contain("readonly int " + field + " = " + prior + ";"));
				if (scan)
					Assert.That(source, Does.Contain("Math.Max(200, "));

				void Fits(long value)
				{
					Assert.That(value, Is.Positive);
					Assert.That(scan ? Math.Max(200L, checked(value * 4L)) : value,
						Is.LessThanOrEqualTo(BotLeaseTable<int>.PartingLimit));
				}

				Fits(prior);
				foreach (Match m in Regex.Matches(yaml, @"(?m)^[ \t]*" + field + @":[ \t]*([^#\r\n]+)"))
					Fits(long.Parse(m.Groups[1].Value.Trim(), System.Globalization.CultureInfo.InvariantCulture));
			}

			Pin("Cameo", "BotModules/GarrisonContestBotModule", "ScanInterval", 100, true);
			Pin("Cameo", "BotModules/GarrisonDefenseBotModule", "ScanInterval", 150, true);
			Pin("Cameo", "BotModules/LoadCargoBotModuleAS", "ScanTick", 317, true);
			Pin("CA", "BotModules/LoadGarrisonerBotModuleCA", "ScanTick", 457, true);
			Pin("Cameo", "BotModules/EngineerBotModule", "LeaseTicks", 3000, false);
			Pin("Cameo", "BotModules/EngineerBotModule", "PartingLeaseTicks", 25, false);
			Pin("Fransbot", "FransTransportCommanderBotModule", "TransportLeaseTicks", 250, false);
			Assert.That(Regex.Matches(yaml, @"(?m)^[ \t]*ScanTick:[ \t]*799\b").Count, Is.EqualTo(2));
		}
	}
}
