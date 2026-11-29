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

namespace OpenRA.Mods.Cameo.Test
{
	// DEF-LANES P3b arming (row def_lanes_gate): on in the one generic planner block only, off in code.
	[TestFixture]
	public class LaneGatesArmTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheGatesAreArmedOnceInTheGenericPlannerWithTheirPriorsAndStayOffInCode()
		{
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Regex.Matches(yaml, "LaneGates:").Count, Is.EqualTo(1), "one block only");

			var start = yaml.IndexOf("\tDefenseCoveragePlanner:\n\t\tEnabled: true\n\t\tRequiresCondition: genericbot\n", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), "the planner is a genericbot trait: classic never has it");
			var end = yaml.IndexOf("\n\t# BP-1", start, StringComparison.Ordinal);
			var block = yaml[start..end];
			Assert.That(block, Does.Contain("\t\tLaneGates: true\n\t\tGateFloorPermille: 1000\n\t\tGateReachCells: 6\n\t\tGateUnbuildableTicks: 1500\n" +
				"\t\tGatePledgeTicks: 750\n\t\tGateCoverMinCount: 2\n"));
			Assert.That(block, Does.Contain("\t\tLaneDefences: true\n"), "the gates need the lanes");
			Assert.That(block, Does.Contain("\t\tPlaceRetryMemory: true\n"), "a refused gate cell is only reported with the retry memory on");

			var planner = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/DefenseCoveragePlanner.cs"));
			Assert.That(planner, Does.Contain("public readonly bool LaneGates = false;"));
		}
	}
}
