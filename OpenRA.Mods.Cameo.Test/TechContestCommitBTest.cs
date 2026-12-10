#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>TECH-CONTEST-01 Commit B: the scan cadence (PERF rule: ticks 0-10 skipped) and the rules-level pin of test (c).
	/// Limit of (c): it reads the shipped tech.yaml text. It does not run TransformOnCapture or SpawnActorOnDeath in a world; that
	/// runtime path is a follow-up (design HAIKU_02 section 4, harness option ii).</summary>
	[TestFixture]
	public sealed class TechContestCommitBTest
	{
		[Test]
		public void ScanSkipsTicksZeroToTenAndRunsOnItsCadence()
		{
			for (var tick = 0; tick <= TechContestRules.ScanSkipTicks; tick++)
				Assert.That(TechContestRules.ScanDue(tick, 0), Is.False, "ticks 0-10 are excluded from every gate, tick " + tick);

			Assert.That(TechContestRules.ScanDue(11, 0), Is.True, "the first scan is tick 11");
			Assert.That(TechContestRules.ScanDue(200, 201), Is.False, "not due before the scheduled tick");
			Assert.That(TechContestRules.ScanDue(201, 201), Is.True, "due on the scheduled tick");
		}

		[Test]
		public void NextScanTickStaysInsideTheHundredToOneFortyNineWindow()
		{
			Assert.That(TechContestRules.NextScanTick(500, 0), Is.EqualTo(600));
			Assert.That(TechContestRules.NextScanTick(500, TechContestRules.ScanJitterTicks - 1), Is.EqualTo(649));
			Assert.That(TechContestRules.NextScanTick(500, 9999), Is.EqualTo(649), "the offset is clamped to the jitter window");
			Assert.That(TechContestRules.NextScanTick(500, -5), Is.EqualTo(600), "a negative offset is clamped to zero");
		}

		[Test]
		public void OilDerrickHuskCapturesBackToOilDerrick()
		{
			var tech = ReadRules("tech.yaml");

			var husk = Block(tech, "OILB.Husk");
			Assert.That(husk, Is.Not.Null, "OILB.Husk is defined");
			Assert.That(husk.Any(l => l.Trim() == "TransformOnCapture:"), Is.True, "the husk transforms on capture");
			Assert.That(husk.Any(l => l.Trim() == "IntoActor: OILB"), Is.True, "a captured husk becomes OILB");

			var derrick = Block(tech, "OILB");
			Assert.That(derrick, Is.Not.Null, "OILB is defined");
			Assert.That(derrick.Any(l => l.Trim() == "Capturable:"), Is.True, "the derrick is capturable");
			Assert.That(derrick.Any(l => l.Trim() == "SpawnActorOnDeath:"), Is.True, "destroying the derrick leaves a husk");
		}

		/// <summary>The top-level block named <paramref name="name"/>: its own lines, until the next column-0 key.</summary>
		static List<string> Block(string text, string name)
		{
			var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
			var start = lines.FindIndex(l => l == name + ":");
			if (start < 0)
				return null;

			var block = new List<string>();
			for (var i = start + 1; i < lines.Count; i++)
			{
				var line = lines[i];
				if (line.Length > 0 && line[0] != '\t' && line[0] != ' ' && line[0] != '#')
					break;

				block.Add(line);
			}

			return block;
		}

		static string ReadRules(string file)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "mod.config found above the test binaries");
			return File.ReadAllText(Path.Combine(dir.FullName, "mods", "cameo", "rules", file));
		}
	}
}
