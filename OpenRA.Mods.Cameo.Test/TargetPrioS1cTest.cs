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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TARGET-PRIO TP-2 S1c (CHATGPT_S9_TRIAGE_01 row 4, S10 row 16): the chosen target's kill set is refined by a bounded exact subset
	// search (least overkill, then the earlier last shot, then fewer shooters; a tie keeps the greedy set). Row tp_alloc_subset, off in code.
	[TestFixture]
	public sealed class TargetPrioS1cTest
	{
		static TargetPrioAllocator New(int shooters, int targets, bool subset, int interval = 10, int horizon = 40)
		{
			var a = new TargetPrioAllocator();
			a.Reset(shooters, targets);
			a.Interval = interval;
			a.Horizon = horizon;
			a.SubsetSearch = subset;
			for (var i = 0; i < shooters; i++)
				a.ShooterId[i] = (uint)(100 + i);

			for (var j = 0; j < targets; j++)
			{
				a.TargetId[j] = (uint)(1 + j);
				a.Strength[j] = 1000;
			}

			return a;
		}

		static void Shot(TargetPrioAllocator a, int i, int j, long volley, int impact = 0)
		{
			a.Volley[TargetPrioAllocator.Pair(i, j)] = volley;
			a.Impact[TargetPrioAllocator.Pair(i, j)] = impact;
		}

		static int[] On(TargetPrioAllocator a, int j) => Enumerable.Range(0, a.ShooterCount).Where(i => a.Assigned[i] == j).ToArray();

		static long Sum(TargetPrioAllocator a, int j) => On(a, j).Sum(i => a.Volley[TargetPrioAllocator.Pair(i, j)]);

		static int Latest(TargetPrioAllocator a, int j) => On(a, j).Select(i => a.Impact[TargetPrioAllocator.Pair(i, j)]).DefaultIfEmpty(0).Max();

		static TargetPrioAllocator ThreeVolleys(bool subset)
		{
			// ChatGPT S9 row 4: need 100, volleys 90 / 60 / 40. Greedy + trim keeps 90 + 60 = 150; the best set is 60 + 40 = 100.
			var a = New(3, 1, subset);
			a.Need[0] = 100;
			Shot(a, 0, 0, 90);
			Shot(a, 1, 0, 60);
			Shot(a, 2, 0, 40);
			a.Plan();
			return a;
		}

		[Test]
		public void OffKeepsTheGreedySetAndTakesNoSearchStep()
		{
			var a = ThreeVolleys(false);
			Assert.That(On(a, 0), Is.EqualTo(new[] { 0, 1 }));
			Assert.That(a.SubsetSteps, Is.Zero);
		}

		[Test]
		public void OnFindsTheZeroOverkillSet()
		{
			var a = ThreeVolleys(true);
			Assert.That(On(a, 0), Is.EqualTo(new[] { 1, 2 }), "60 + 40 = 100, no overkill");
			Assert.That(a.Assigned[0], Is.EqualTo(-1), "the 90 goes on to the next target");
			Assert.That(a.Reason[1], Is.EqualTo(TargetPrioAssignReason.KillSet));
			Assert.That(a.State[0], Is.EqualTo(TargetPrioTargetState.Covered));
			Assert.That(a.SubsetSteps, Is.GreaterThan(0).And.LessThanOrEqualTo(TargetPrioAllocator.SubsetStepCap));
		}

		[Test]
		public void ARefinedSetOfTwoIsAKillSetNotAFinisher()
		{
			// Greedy: the 150 alone (07 F2 finisher). The search finds 60 + 40 = 100 inside the same landing time.
			for (var pass = 0; pass < 2; pass++)
			{
				var a = New(3, 1, pass == 1);
				a.Need[0] = 100;
				Shot(a, 0, 0, 150);
				Shot(a, 1, 0, 60);
				Shot(a, 2, 0, 40);
				a.Plan();
				if (pass == 0)
				{
					Assert.That(On(a, 0), Is.EqualTo(new[] { 0 }));
					Assert.That(a.Reason[0], Is.EqualTo(TargetPrioAssignReason.Finisher));
				}
				else
				{
					Assert.That(On(a, 0), Is.EqualTo(new[] { 1, 2 }));
					Assert.That(a.Reason[1], Is.EqualTo(TargetPrioAssignReason.KillSet));
					Assert.That(a.Reason[2], Is.EqualTo(TargetPrioAssignReason.KillSet));
				}
			}
		}

		[Test]
		public void AOneShooterResultStaysAFinisher()
		{
			var a = New(3, 1, true);
			a.Need[0] = 100;
			Shot(a, 0, 0, 100);
			Shot(a, 1, 0, 60);
			Shot(a, 2, 0, 40);
			a.Plan();
			Assert.That(On(a, 0), Is.EqualTo(new[] { 0 }), "100 alone: no overkill and fewer shooters than 60 + 40");
			Assert.That(a.Reason[0], Is.EqualTo(TargetPrioAssignReason.Finisher));
		}

		[Test]
		public void TheSearchNeverWaitsLongerThanTheGreedySet()
		{
			// Greedy: 90 + 60 at a = 0 (overkill 50). 60 + 40 is exact but its 40 lands at a = 9, and 90 + 20 (overkill 10) lands at a = 2:
			// both are later than the greedy set, so neither is in the pool and the greedy set stays.
			var a = New(4, 1, true);
			a.Need[0] = 100;
			Shot(a, 0, 0, 90, 0);
			Shot(a, 1, 0, 20, 2);
			Shot(a, 2, 0, 60, 0);
			Shot(a, 3, 0, 40, 9);
			a.Plan();
			Assert.That(On(a, 0), Is.EqualTo(new[] { 0, 2 }));
			Assert.That(Latest(a, 0), Is.Zero);
		}

		[Test]
		public void AFullTieKeepsTheGreedySet()
		{
			// Twelve equal volleys, need 61: every seven-shooter set has the same key, so the greedy set (lowest ids) stays.
			var off = New(12, 1, false);
			var on = New(12, 1, true);
			foreach (var a in new[] { off, on })
			{
				a.Need[0] = 61;
				for (var i = 0; i < 12; i++)
					Shot(a, i, 0, 10);

				a.Plan();
			}

			Assert.That(On(on, 0), Is.EqualTo(On(off, 0)));
			Assert.That(On(on, 0), Has.Length.EqualTo(7));
			Assert.That(on.SubsetSteps, Is.LessThanOrEqualTo(TargetPrioAllocator.SubsetStepCap));
		}

		[Test]
		public void TheStepCapHoldsOnAFullSquadAndTheResultStillKills()
		{
			// 40 shooters with distinct odd volleys: the pool is capped at 12, the search at 4096 steps (whichever it reaches first).
			var a = New(40, 1, true);
			a.Need[0] = 1001;
			for (var i = 0; i < 40; i++)
				Shot(a, i, 0, 2 * i + 101);

			a.Plan();
			Assert.That(a.SubsetSteps, Is.LessThanOrEqualTo(TargetPrioAllocator.SubsetStepCap));
			Assert.That(Sum(a, 0), Is.GreaterThanOrEqualTo(1001));
			Assert.That(a.Approximate, Is.True, "40 candidates, a pool of 12: the pool is truncated (Fable F2)");
		}

		[Test]
		public void NoBudgetLeftKeepsTheGreedySetAndFlagsItApproximate()
		{
			// Fable F1: a later plan of the same tick with the bot's step budget spent keeps the greedy incumbent.
			var a = New(3, 1, true);
			a.SubsetStepBudget = 0;
			a.Need[0] = 100;
			Shot(a, 0, 0, 90);
			Shot(a, 1, 0, 60);
			Shot(a, 2, 0, 40);
			a.Plan();
			Assert.That(On(a, 0), Is.EqualTo(new[] { 0, 1 }), "the greedy 90 + 60");
			Assert.That(a.SubsetSteps, Is.Zero);
			Assert.That(a.Approximate, Is.True);
		}

		[Test]
		public void ACutSearchIsApproximateAndAFullOneIsNot()
		{
			var cut = New(3, 1, true);
			cut.SubsetStepBudget = 2;
			cut.Need[0] = 100;
			Shot(cut, 0, 0, 90);
			Shot(cut, 1, 0, 60);
			Shot(cut, 2, 0, 40);
			cut.Plan();
			Assert.That(cut.SubsetSteps, Is.EqualTo(2));
			Assert.That(cut.Approximate, Is.True, "the budget cut the search");
			Assert.That(Sum(cut, 0), Is.GreaterThanOrEqualTo(100), "a cut search still returns a set that kills");

			Assert.That(ThreeVolleys(true).Approximate, Is.False, "three candidates, a full budget: exact");
			Assert.That(ThreeVolleys(false).Approximate, Is.False, "off: never flagged");
		}

		[Test]
		public void OnMatchesTheBruteForceOptimumAndIsNeverWorseThanGreedy()
		{
			// Up to 10 shooters (at most 2047 search nodes, below the cap): the result equals the exact optimum over every
			// subset that lands no later than the greedy set, under the key (overkill, latest a, size).
			var rng = new Random(20261209);
			for (var run = 0; run < 300; run++)
			{
				var n = rng.Next(2, 11);
				var volleys = new long[n];
				var impacts = new int[n];
				for (var i = 0; i < n; i++)
				{
					volleys[i] = rng.Next(1, 101);
					impacts[i] = rng.Next(0, 6);
				}

				var need = rng.Next(1, (int)Math.Max(2, volleys.Sum()) + 1);
				var off = New(n, 1, false);
				var on = New(n, 1, true);
				foreach (var a in new[] { off, on })
				{
					a.Need[0] = need;
					for (var i = 0; i < n; i++)
						Shot(a, i, 0, volleys[i], impacts[i]);

					a.Plan();
				}

				var greedyOver = Sum(off, 0) - need;
				var greedyLatest = Latest(off, 0);
				var onOver = Sum(on, 0) - need;
				Assert.That(onOver, Is.GreaterThanOrEqualTo(0), "run " + run);
				Assert.That(onOver, Is.LessThanOrEqualTo(greedyOver), "run " + run);

				long bestOver = long.MaxValue;
				var bestLatest = int.MaxValue;
				var bestSize = int.MaxValue;
				for (var mask = 1; mask < 1 << n; mask++)
				{
					long sum = 0;
					var latest = 0;
					var size = 0;
					var ok = true;
					for (var i = 0; i < n && ok; i++)
					{
						if ((mask & (1 << i)) == 0)
							continue;

						if (impacts[i] > greedyLatest)
							ok = false;

						sum += volleys[i];
						latest = Math.Max(latest, impacts[i]);
						size++;
					}

					if (!ok || sum < need)
						continue;

					// The full key of the code (Haiku FIX): overkill, then latest a, then size (the smallest popcount).
					var over = sum - need;
					if (over < bestOver || (over == bestOver && (latest < bestLatest || (latest == bestLatest && size < bestSize))))
					{
						bestOver = over;
						bestLatest = latest;
						bestSize = size;
					}
				}

				Assert.That(onOver, Is.EqualTo(bestOver), "run " + run);
				Assert.That(Latest(on, 0), Is.EqualTo(bestLatest), "run " + run);
				Assert.That(On(on, 0).Length, Is.EqualTo(bestSize), "run " + run);
				Assert.That(on.Approximate, Is.False, "run " + run + ": at most 10 candidates and a full budget, so the search is exact");
			}
		}

		[Test]
		public void ThePlanIsDeterministic()
		{
			var a = ThreeVolleys(true);
			var first = a.Assigned.Take(3).ToArray();
			a.Plan();
			Assert.That(a.Assigned.Take(3).ToArray(), Is.EqualTo(first));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheRowIsOffInCodeAndSpendsOneStepBudgetPerBotPerTick()
		{
			Assert.That(AblationIds.TargetPrioAllocSubset, Is.EqualTo("tp_alloc_subset"));
			Assert.That(Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.TargetPrio.cs"), Does.Contain("public readonly bool TargetPrioAllocSubset = false;"));
			Assert.That(System.Text.RegularExpressions.Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tTargetPrioAllocSubset: true\n").Count, Is.EqualTo(6),
				"F8: armed in the six generic blocks, not in classic");

			var src = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TargetPrio.cs");
			Assert.That(src, Does.Contain("internal bool TpAllocSubsetOn => Info.TargetPrioAllocSubset && TpAllocOn && !ablateTpAllocSubset.Off(Player, AblationIds.TargetPrioAllocSubset);"));
			Assert.That(src, Does.Contain("alloc.SubsetSearch = subset;"));
			// Fable F1 ruling: one budget per bot per tick, shared by every plan of the tick, on its own counter (not the pair quota).
			Assert.That(src, Does.Contain("if (tpStepsTick != now)\n\t\t\t{\n\t\t\t\ttpStepsTick = now;\n\t\t\t\ttpStepsUsed = 0;\n\t\t\t}"));
			Assert.That(src, Does.Contain("alloc.SubsetStepBudget = Math.Max(0, TargetPrioAllocator.SubsetStepCap - tpStepsUsed);"));
			Assert.That(src, Does.Contain("alloc.Plan();\n\t\t\t\tpairs += alloc.Pairs;\n\n"));
			Assert.That(src, Does.Contain("tpStepsUsed += alloc.SubsetSteps;"));
			Assert.That(src, Does.Not.Contain("tpPairsUsed += alloc.SubsetSteps"), "steps are not charged to the pair quota");

			// Fable F2: the approximate flag reaches the tp_plan decision row.
			Assert.That(src, Does.Contain("approximate |= alloc.Approximate;"));
			Assert.That(src, Does.Contain(".Bool(\"approximate\", approximate)"));
		}
	}
}
