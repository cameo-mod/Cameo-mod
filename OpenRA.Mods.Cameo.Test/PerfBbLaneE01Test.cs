#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>PERF-BB-01 lane E (#2): the radar scoring reads the approach once per candidate. The single pass returns the same two counts as the
	/// in-range loop and NewCoverageCount it replaces.</summary>
	[TestFixture]
	public sealed class PerfBbLaneE01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		[TestCase(1, 3, 40, 60)]
		[TestCase(7, 12, 200, 120)]
		[TestCase(19, 0, 50, 30)]
		[TestCase(23, 25, 300, 400)]
		public void SinglePassCountsEqualTheTwoOriginalScans(int seed, int range, int approachCount, int coveredCount)
		{
			var random = new Random(seed);
			CPos Rand() => new CPos(random.Next(-40, 41), random.Next(-40, 41));
			var approach = Enumerable.Range(0, approachCount).Select(_ => Rand()).Distinct().ToList();
			var covered = new HashSet<CPos>(approach.OrderBy(_ => random.Next()).Take(coveredCount)
				.Concat(Enumerable.Range(0, 5).Select(_ => Rand())));

			for (var i = 0; i < 200; i++)
			{
				var cell = Rand();
				var r2 = range * range;
				var inRangeBefore = 0;
				foreach (var c in approach)
					if ((c - cell).LengthSquared <= r2)
						inRangeBefore++;

				var newCovBefore = BaseFrontBackPlannerBotModule.NewCoverageCount(cell, range, approach, covered);
				var (inRange, newCov) = BaseFrontBackPlannerBotModule.CoverageCounts(cell, range, approach, covered);
				Assert.That(inRange, Is.EqualTo(inRangeBefore), $"in range, cell {cell}");
				Assert.That(newCov, Is.EqualTo(newCovBefore), $"new coverage, cell {cell}");
			}
		}

		[Test]
		public void ChooseRadarCellScansTheApproachOnce()
		{
			var text = Source("mods/Cameo/Traits/BotModules/BaseFrontBackPlannerBotModule.cs");
			var start = text.IndexOf("public static FrontBackPick ChooseRadarCell(", StringComparison.Ordinal);
			var end = text.IndexOf("public static FrontBackPick ChooseProductionCell(", start, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			Assert.That(end, Is.GreaterThan(start));

			var body = text[start..end];
			Assert.That(body, Does.Contain("CoverageCounts(cell, rangeCells, approach, covered)"));
			Assert.That(body, Does.Not.Contain("NewCoverageCount(").And.Not.Contain("foreach (var c in approach)"));
		}
	}
}
