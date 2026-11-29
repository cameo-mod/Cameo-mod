#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-BOUND-02 (ChatGPT Review 01 CR-002, CR-007; Review 02 CR-020, CR-021). Source pins for the bounded paths, plus exact parity for CR-002.
	[TestFixture]
	public sealed class PerfBound02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// Reference: the original exact greedy (every unit x target pair each round). CR-002 parity is checked against this.
		static List<(int Unit, int Target)> ExactGreedy(IReadOnlyList<(int X, int Y)> units, IReadOnlyList<(int X, int Y)> targets)
		{
			var result = new List<(int, int)>();
			var unitTaken = new bool[units.Count];
			var targetTaken = new bool[targets.Count];
			for (var n = Math.Min(units.Count, targets.Count); n > 0; n--)
			{
				long best = long.MaxValue;
				var bu = -1;
				var bt = -1;
				for (var u = 0; u < units.Count; u++)
				{
					if (unitTaken[u])
						continue;

					for (var t = 0; t < targets.Count; t++)
					{
						if (targetTaken[t])
							continue;

						long dx = units[u].X - targets[t].X;
						long dy = units[u].Y - targets[t].Y;
						var d = dx * dx + dy * dy;
						if (d < best)
						{
							best = d;
							bu = u;
							bt = t;
						}
					}
				}

				if (bu < 0)
					break;

				unitTaken[bu] = true;
				targetTaken[bt] = true;
				result.Add((bu, bt));
			}

			return result;
		}

		[Test]
		public void CrateAssignmentIsTheExactGreedyWhenEveryTargetIsACandidate()
		{
			var units = new List<(int X, int Y)>();
			var targets = new List<(int X, int Y)>();
			var seed = 7;
			for (var i = 0; i < 12; i++)
			{
				seed = (seed * 1103515245 + 12345) & 0x7fffffff;
				units.Add((seed % 60, (seed / 60) % 60));
			}

			for (var i = 0; i < 8; i++)
			{
				seed = (seed * 1103515245 + 12345) & 0x7fffffff;
				targets.Add((seed % 60, (seed / 60) % 60));
			}

			var expected = ExactGreedy(units, targets);
			Assert.That(CrateReserveCA.AssignDistinct(units, targets, targets.Count), Is.EqualTo(expected), "K = target count is the exact greedy");
			Assert.That(CrateReserveCA.AssignDistinct(units, targets, int.MaxValue), Is.EqualTo(expected), "a huge K must not overflow and is still exact");
			Assert.That(CrateReserveCA.AssignDistinct(units, targets), Is.EqualTo(expected), "the default K covers these small inputs");
		}

		[Test]
		public void CrateAssignmentLeavesNoUnitIdleWhileAFreeTargetRemains()
		{
			// Three units in one place, one nearby target, and far targets: with K = 1 two units lose their only candidate and must take the free far targets.
			var units = new[] { (0, 0), (0, 0), (0, 0) };
			var targets = new[] { (1, 0), (50, 0), (60, 0) };
			var pairs = CrateReserveCA.AssignDistinct(units, targets, 1);
			Assert.That(pairs.Count, Is.EqualTo(3), "every unit gets a target");
			Assert.That(pairs.Select(p => p.Target).Distinct().Count(), Is.EqualTo(3), "distinct targets");
		}

		[Test]
		public void TheCrateNearestLimitIsTheDefaultBound()
		{
			var c = Source("mods/CA/Traits/BotModules/BotModuleLogic/CrateReserveCA.cs");
			Assert.That(c, Does.Contain("public const int NearestTargetsPerUnit = 8;"));
			Assert.That(c, Does.Contain("int nearestPerUnit = NearestTargetsPerUnit"));
		}

		[Test]
		public void TheCargoPathChecksAreBudgetedPerVisitAndResumed()
		{
			var c = Source("mods/Cameo/Traits/BotModules/LoadCargoBotModuleAS.cs");
			Assert.That(c, Does.Contain("public readonly int PathQueriesPerVisit = 8;"));
			Assert.That(c, Does.Contain("if (pathQueries >= budget)"), "a visit stops at the budget");
			Assert.That(c, Does.Contain("passengerCursor = index;"), "the next visit resumes where this one stopped");
			Assert.That(Regex.IsMatch(c, @"\.ToList\(\);\s*var orderedActors"), "the passenger list is materialised once per visit");
		}

		[Test]
		public void TheMcvHealthyBaseReturnsBeforeTheProducerListIsBuilt()
		{
			var c = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(Regex.IsMatch(c, @"if \(mcvNeedCheckTick >= 0 && now - mcvNeedCheckTick < 25 && !mcvNeeded\)\s*return;\s*var queues = world\.ActorsWithTrait<ProductionQueue>\(\)"),
				"CR-020: the healthy-base return comes before the global ProductionQueue list");
		}

		[Test]
		public void TheVisitCensusIsBuiltInsideTheVisitAndResetInFinally()
		{
			var c = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(c, Does.Contain("inVisit = true;"));
			Assert.That(Regex.IsMatch(c, @"finally\s*\{\s*inVisit = false;\s*visitOwnedByName = null;\s*\}"),
				"CR-021: the census and the visit flag are dropped at the end of every visit, including a thrown one");
		}

		[Test]
		public void TheLimitGateReadsTheVisitCensusNotALiveScan()
		{
			var c = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(c, Does.Contain("OwnedCount(name) >= Info.UnitLimits[name]"));
			Assert.That(Regex.IsMatch(c, @"world\.Actors\.Count\(a => !a\.IsDead && a\.Owner == player && a\.Info\.Name == name\)\s*>=\s*Info\.UnitLimits"),
				"no live world.Actors.Count by Info.Name left in the limit gate");
			Assert.That(c, Does.Contain("headroom = limit - OwnedCount(name);"), "the batch headroom uses the same census");
		}
	}
}
