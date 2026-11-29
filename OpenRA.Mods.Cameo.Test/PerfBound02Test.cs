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
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-BOUND-02 (ChatGPT Review 01 CR-002, CR-007; Review 02 CR-020, CR-021). Behaviour tests drive the real code: CrateReserveCA.AssignDistinct
	// and PassengerPathScan.Candidates. Source pins are kept only for the two CR-020/021 structures that have no pure seam.
	[TestFixture]
	public sealed class PerfBound02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The live owner/name count the unit-limit gate used before CR-021: a world scan compared with the limit. Narrow on purpose: the
		// census fallback that OwnedCount keeps outside a visit is a bare scan with no comparison, and it must not match.
		static bool LiveLimitGateScanPresent(string text) =>
			Regex.IsMatch(text, @"world\.Actors\.Count\(a => !a\.IsDead && a\.Owner == player && a\.Info\.Name == name\)\s*>=\s*Info\.UnitLimits");

		// Reference: the original exact greedy (every unit x target pair each round). CR-002 must match it for every K.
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

		static List<(int X, int Y)> RandomPoints(Random rng, int count, int range)
		{
			var points = new List<(int X, int Y)>();
			for (var i = 0; i < count; i++)
				points.Add((rng.Next(range), rng.Next(range)));

			return points;
		}

		// CR-002 ----------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void CrateAssignmentIsTheExactGreedyForEveryPoolSizeOnRandomInputsWithTies()
		{
			var rng = new Random(20261129);
			for (var round = 0; round < 200; round++)
			{
				// A small grid forces equal distances, so the (distance, unit, target) tie rule is exercised on every round.
				var units = RandomPoints(rng, rng.Next(1, 13), 6);
				var targets = RandomPoints(rng, rng.Next(1, 13), 6);
				var expected = ExactGreedy(units, targets);
				foreach (var k in new[] { 1, 2, 3, 8, int.MaxValue })
					Assert.That(CrateReserveCA.AssignDistinct(units, targets, k), Is.EqualTo(expected), $"round {round}, K {k}");
			}
		}

		[Test]
		public void CrateAssignmentOfAContestedTargetGoesToTheGlobalNearestUnit()
		{
			// Terra's case: crates at x=0..7 and x=100. Eight units stand on 0..7 and take the first eight crates. The units at x=40 and
			// x=49 contest the crate at x=100; the global nearest is x=49 (distance 51) before x=40 (distance 60).
			var crates = new List<(int X, int Y)>();
			for (var x = 0; x < 8; x++)
				crates.Add((x, 0));
			crates.Add((100, 0));

			var units = new List<(int X, int Y)>();
			for (var x = 0; x < 8; x++)
				units.Add((x, 0));
			units.Add((40, 0)); // index 8
			units.Add((49, 0)); // index 9

			var expected = ExactGreedy(units, crates);
			foreach (var k in new[] { 1, 8, int.MaxValue })
			{
				var pairs = CrateReserveCA.AssignDistinct(units, crates, k);
				Assert.That(pairs, Is.EqualTo(expected), $"K {k}: exact greedy");
				Assert.That(pairs, Does.Contain((9, 8)), $"K {k}: the unit at x=49 takes the crate at x=100");
				Assert.That(pairs, Does.Not.Contain((8, 8)), $"K {k}: the unit at x=40 does not");
			}
		}

		[Test]
		public void CrateAssignmentLeavesNoUnitIdleWhileAFreeTargetRemains()
		{
			// Three units in one place, one nearby target and two far ones: with K = 1 two units lose their only pooled target and must take the far ones.
			var units = new[] { (0, 0), (0, 0), (0, 0) };
			var targets = new[] { (1, 0), (50, 0), (60, 0) };
			var pairs = CrateReserveCA.AssignDistinct(units, targets, 1);
			Assert.That(pairs.Count, Is.EqualTo(3), "every unit gets a target");
			Assert.That(pairs.Select(p => p.Target).Distinct().Count(), Is.EqualTo(3), "distinct targets");
		}

		[Test]
		public void AssignmentHandlesEmptyInputs()
		{
			var some = new[] { (1, 1), (2, 2) };
			Assert.That(CrateReserveCA.AssignDistinct(new (int, int)[0], some), Is.Empty);
			Assert.That(CrateReserveCA.AssignDistinct(some, new (int, int)[0]), Is.Empty);
		}

		[Test]
		public void TheDefaultCrateBoundIsEightNearestPerUnit()
		{
			Assert.That(CrateReserveCA.NearestTargetsPerUnit, Is.EqualTo(8));
		}

		// CR-007 ----------------------------------------------------------------------------------------------------------------------------

		// One visit: the passengers whose path exists, in scan order, and the number of path checks the visit made.
		static List<string> Scan(string[] list, HashSet<string> reachable, int budget, PassengerResume<string> resume, out int checks)
		{
			var count = 0;
			var found = PassengerPathScan.Candidates(list, x => x, x =>
			{
				count++;
				return reachable.Contains(x);
			}, budget, resume).ToList();
			checks = count;
			return found;
		}

		static string[] Names(string prefix, int count)
		{
			var names = new List<string>();
			for (var i = 1; i <= count; i++)
				names.Add(prefix + i);

			return names.ToArray();
		}

		[Test]
		public void WithTheBudgetOffEveryPassengerIsCheckedNearestFirst()
		{
			var list = new[] { "a", "b", "c", "d", "e", "f", "g", "h", "i", "j" };
			var resume = new PassengerResume<string>();
			var found = Scan(list, new HashSet<string> { "a", "c" }, 0, resume, out var checks);
			Assert.That(found, Is.EqualTo(new[] { "a", "c" }), "the old full scan, in order");
			Assert.That(checks, Is.EqualTo(10), "every passenger is checked");
			Assert.That(resume.Has, Is.False, "no resume point with the budget off");
		}

		[Test]
		public void AVisitThatFitsTheBudgetChecksEverythingAndClearsTheResumePoint()
		{
			var list = new[] { "a", "b", "c", "d", "e" };
			var resume = new PassengerResume<string> { Has = true, At = "d" };
			var found = Scan(list, new HashSet<string> { "e" }, 8, resume, out var checks);
			Assert.That(found, Is.EqualTo(new[] { "e" }));
			Assert.That(checks, Is.EqualTo(5), "five passengers, budget eight: all checked, from the nearest");
			Assert.That(resume.Has, Is.False);
		}

		[Test]
		public void ABudgetedVisitChecksAtMostTheBudgetAndRecordsTheFirstUncheckedPassenger()
		{
			var list = Names("p", 12);
			var resume = new PassengerResume<string>();
			var found = Scan(list, new HashSet<string> { "p12" }, 8, resume, out var checks);
			Assert.That(found, Is.Empty, "the reachable passenger is past the budget on this visit");
			Assert.That(checks, Is.EqualTo(8), "at most the budget");
			Assert.That(resume.Has, Is.True);
			Assert.That(resume.At, Is.EqualTo("p9"), "the first unchecked passenger is the resume point");
		}

		[Test]
		public void AlternatingTransportsDoNotStarveTheNinthPassenger()
		{
			// Transport A has nine candidates: the first eight are unreachable, the ninth is reachable. Transport B has three, all reachable,
			// and is visited between every pair of A visits. Each transport keeps its own resume point.
			var reachable = new HashSet<string> { "a9", "b1", "b2", "b3" };
			var listA = Names("a", 9);
			var listB = new[] { "b1", "b2", "b3" };
			var resumeA = new PassengerResume<string>();
			var resumeB = new PassengerResume<string>();

			var visitsToReachA9 = 0;
			for (var visit = 1; visit <= 5 && visitsToReachA9 == 0; visit++)
			{
				var foundA = Scan(listA, reachable, 8, resumeA, out _);
				if (foundA.Contains("a9"))
					visitsToReachA9 = visit;

				Scan(listB, reachable, 8, resumeB, out _);
			}

			Assert.That(visitsToReachA9, Is.EqualTo(2), "visit 1 checks a1..a8 and leaves a9 as the resume point; visit 2 starts at a9");
		}

		[Test]
		public void ASharedResumePointWouldStarveTheNinthPassenger()
		{
			// The counter-example the test above guards against: one resume point shared by A and B. B's small list clears it, so A restarts
			// at the nearest every time and never reaches a9. This proves the alternating test would have failed on the shared design.
			var reachable = new HashSet<string> { "a9", "b1", "b2", "b3" };
			var listA = Names("a", 9);
			var listB = new[] { "b1", "b2", "b3" };
			var shared = new PassengerResume<string>();

			var reached = false;
			for (var visit = 1; visit <= 5 && !reached; visit++)
			{
				reached = Scan(listA, reachable, 8, shared, out _).Contains("a9");
				Scan(listB, reachable, 8, shared, out _);
			}

			Assert.That(reached, Is.False, "the shared design starves a9");
		}

		[Test]
		public void ACandidateInsertedNearerThanTheResumePointDoesNotMoveIt()
		{
			// Visit 1 leaves a9 as the resume point. Before visit 2 a new unreachable passenger appears at the nearest end. The resume point is
			// still a candidate, so visit 2 starts there and reaches a9.
			var reachable = new HashSet<string> { "a9" };
			var resume = new PassengerResume<string>();
			Scan(Names("a", 9), reachable, 8, resume, out _);
			Assert.That(resume.At, Is.EqualTo("a9"));

			var listWithNewcomer = new[] { "new0", "a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8", "a9" };
			var found = Scan(listWithNewcomer, reachable, 8, resume, out _);
			Assert.That(found, Is.EqualTo(new[] { "a9" }), "the resume point survives a new candidate at the nearest end");
		}

		[Test]
		public void AVanishedResumePointRestartsAtTheNearestAndStillReachesALaterCandidate()
		{
			// Visit 1 leaves a9 as the resume point. Before visit 2, a9 leaves the list and a reachable q10 arrives at the end. The resume point
			// is gone, so visit 2 restarts at the nearest and checks a1..a8 (budget spent), leaving q10 as the new resume point. Visit 3 reaches q10.
			var reachable = new HashSet<string> { "a9", "q10" };
			var resume = new PassengerResume<string>();
			Scan(Names("a", 9), reachable, 8, resume, out _);

			var list2 = Names("a", 8).Concat(new[] { "q10" }).ToArray();
			var found2 = Scan(list2, reachable, 8, resume, out _);
			Assert.That(found2, Is.Empty, "visit 2 spends its budget on a1..a8 again");
			Assert.That(resume.At, Is.EqualTo("q10"));

			var found3 = Scan(list2, reachable, 8, resume, out _);
			Assert.That(found3, Is.EqualTo(new[] { "q10" }), "visit 3 reaches the new candidate");
		}

		[Test]
		public void TheBudgetBoundsPathChecksOnEveryVisitWhileTheWindowWalksTheWholeList()
		{
			// Twenty passengers, budget three, one reachable passenger at each position in turn: over enough visits every position is reached.
			var list = Names("p", 20);
			var resume = new PassengerResume<string>();
			var reached = new HashSet<string>();
			for (var visit = 0; visit < 40; visit++)
			{
				var reachable = new HashSet<string>(list);
				var found = Scan(list, reachable, 3, resume, out var checks);
				Assert.That(checks, Is.LessThanOrEqualTo(3), $"visit {visit}: at most the budget");
				foreach (var f in found)
					reached.Add(f);
			}

			Assert.That(reached.Count, Is.EqualTo(20), "the window walks the whole list, so every passenger is reached");
		}

		// CR-020 / CR-021 and the source structure -----------------------------------------------------------------------------------------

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
		public void TheUnitLimitGateReadsTheVisitCensusAndHasNoLiveCountScan()
		{
			var c = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(c, Does.Contain("OwnedCount(name) >= Info.UnitLimits[name]"));
			Assert.That(LiveLimitGateScanPresent(c), Is.False, "the unit-limit gate has no live world.Actors.Count compared with the limit");
			Assert.That(c, Does.Contain("headroom = limit - OwnedCount(name);"), "the batch headroom uses the same census");
			// The intended census fallback outside a visit is still a bare scan: the narrowed pin must leave it alone.
			Assert.That(c, Does.Contain("return world.Actors.Count(a => !a.IsDead && a.Owner == player && a.Info.Name == name);"));
		}

		[Test]
		public void TheLiveLimitGatePinIsProvenToFailWhenTheLiveScanReturns()
		{
			// Mutation proof: the real text passes the pin (unmutated = false); put the live gate back and the same check must report it (mutated = true).
			var c = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			var mutated = c.Replace("if (Info.UnitLimits != null &&\n\t\t\t\tInfo.UnitLimits.ContainsKey(name) &&\n\t\t\t\tOwnedCount(name) >= Info.UnitLimits[name])",
				"if (Info.UnitLimits != null &&\n\t\t\t\tInfo.UnitLimits.ContainsKey(name) &&\n\t\t\t\tworld.Actors.Count(a => !a.IsDead && a.Owner == player && a.Info.Name == name) >= Info.UnitLimits[name])");
			Assert.That(mutated, Is.Not.EqualTo(c), "the mutation applied to the real gate text");
			Assert.That(LiveLimitGateScanPresent(c), Is.False, "unmutated: the pin passes on the intended code");
			Assert.That(LiveLimitGateScanPresent(mutated), Is.True, "mutated: the pin catches the live gate");
		}

		[Test]
		public void TheCargoScanIsTheBoundedHelperWithTheBudgetOffByDefault()
		{
			var c = Source("mods/Cameo/Traits/BotModules/LoadCargoBotModuleAS.cs");
			Assert.That(c, Does.Contain("public readonly int PathQueriesPerVisit = 0;"), "CR-007: the budget row is off by default");
			Assert.That(c, Does.Contain("PassengerPathScan.Candidates("));
			Assert.That(c, Does.Contain("readonly Dictionary<Actor, PassengerResume<Actor>> passengerResumes"), "the resume point is per transport");
		}

		// The trait's location and description belong to LoadCargoBotModuleASInfo, directly above its class.
		static readonly System.Text.RegularExpressions.Regex InfoAttributesPattern = new Regex(
			@"\[TraitLocation\(SystemActors\.Player\)\]\s*\n\s*\[Desc\(""Lease-aware port of AS LoadCargoBotModule[^\n]*\n\s*""while holding a Mission lease[^\n]*\)\]\s*\n\s*public class LoadCargoBotModuleASInfo : ConditionalTraitInfo",
			RegexOptions.None);

		[Test]
		public void TheTraitLocationAndDescAreOnTheInfoClass()
		{
			var c = Source("mods/Cameo/Traits/BotModules/LoadCargoBotModuleAS.cs");
			Assert.That(InfoAttributesPattern.IsMatch(c), Is.True, "TraitLocation and Desc sit directly above LoadCargoBotModuleASInfo");
		}

		[Test]
		public void TheAttributePinIsProvenToFailWhenTheAttributesMoveOntoTheHelper()
		{
			// Mutation proof: move the attributes onto PassengerResume (the bug this pin guards). The pin must then report them missing from Info.
			var c = Source("mods/Cameo/Traits/BotModules/LoadCargoBotModuleAS.cs");
			var attrs = "\t[TraitLocation(SystemActors.Player)]\n\t[Desc(\"Lease-aware port of AS LoadCargoBotModule for genericbot: loads own infantry into allied transports\",\n\t\t\"while holding a Mission lease on every walking passenger so squads cannot re-draft it mid-run.\")]\n";
			var moved = c.Replace(attrs, "").Replace("\tinternal sealed class PassengerResume<TKey>", attrs + "\tinternal sealed class PassengerResume<TKey>");
			Assert.That(moved, Is.Not.EqualTo(c), "the mutation applied");
			Assert.That(InfoAttributesPattern.IsMatch(c), Is.True, "unmutated: the attributes are on Info");
			Assert.That(InfoAttributesPattern.IsMatch(moved), Is.False, "mutated: the pin catches the attributes moved off Info");
		}
	}
}
