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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// FOCUS-FIRE P0 part B: the secondary focus of the exact-kill allocator (pure class) and its wiring (source pins).
	[TestFixture]
	public sealed class TargetPrioSecondaryTest
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static TargetPrioSecondary New(int shooters, int targets)
		{
			var s = new TargetPrioSecondary();
			s.Reset(shooters, targets);
			for (var i = 0; i < shooters; i++)
				s.ShooterId[i] = (uint)(100 + i);
			for (var j = 0; j < targets; j++)
			{
				s.TargetId[j] = (uint)(10 + j);
				s.TargetGroup[j] = 0;
				s.Need[j] = 1000;
				s.Planned[j] = 0;
				s.DistSq[j] = 100 * (j + 1);
			}

			return s;
		}

		[Test]
		public void ATargetNeverTakesMoreThanItsNeed()
		{
			var s = New(5, 1);
			s.Need[0] = 500;
			s.Planned[0] = 100;
			for (var i = 0; i < 5; i++)
				s.Volley[TargetPrioSecondary.Pair(i, 0)] = 150;
			s.Plan();

			var taken = 0;
			for (var i = 0; i < 5; i++)
				if (s.Assigned[i] == 0)
					taken++;

			// 100 planned + 2 x 150 = 400 <= 500 (one more would be 550 > 500): the third shooter stays free (minimum overkill).
			Assert.That(taken, Is.EqualTo(2));
			Assert.That(s.Planned[0], Is.EqualTo(400));
			Assert.That(s.Assigned[2], Is.EqualTo(-1));
		}

		[Test]
		public void AMarginAbovePrimaryNeverLetsASecondaryPastLethal()
		{
			// Terra FIX FIRST: the primary margin (tp.alloc_margin up to 1500) is not read by the secondary; Need is the whole limit.
			var s = New(3, 1);
			s.Need[0] = 400;
			for (var i = 0; i < 3; i++)
				s.Volley[TargetPrioSecondary.Pair(i, 0)] = 200;
			s.Plan();

			Assert.That(s.Planned[0], Is.EqualTo(400));
			Assert.That(s.Assigned[0], Is.EqualTo(0));
			Assert.That(s.Assigned[1], Is.EqualTo(0));
			Assert.That(s.Assigned[2], Is.EqualTo(-1));
		}

		[Test]
		public void PrimaryPlannedBelowEqualAndAboveLethal()
		{
			foreach (var (planned, expected) in new[] { (0L, 1), (100L, 1), (300L, 0), (400L, 0), (900L, 0) })
			{
				var s = New(1, 1);
				s.Need[0] = 400;
				s.Planned[0] = planned;
				s.Volley[TargetPrioSecondary.Pair(0, 0)] = 300;
				s.Plan();

				// 0 + 300 <= 400 and 100 + 300 <= 400 fit; 300 + 300, an exactly covered target and an overkilled one take nothing.
				Assert.That(s.Assigned[0] == 0 ? 1 : 0, Is.EqualTo(expected), "planned " + planned);
			}
		}

		[Test]
		public void TheQuotaBudgetCountsTheAdmissionChargeOnce()
		{
			// Terra 03: quota 100, used 90 (holds the admission 80), primary 20. Without the true-up the admission stays and counts once: 10 left, the total ends at 100, not 160.
			Assert.That(TargetPrioSecondary.Budget(100, 90, 80, 20, false), Is.EqualTo(10));

			// With the true-up the admission is replaced by the primary pairs: 90 - 80 + 20 = 30 charged, 70 left (the total ends at 100).
			Assert.That(TargetPrioSecondary.Budget(100, 90, 80, 20, true), Is.EqualTo(70));

			// Never negative; huge inputs do not wrap.
			Assert.That(TargetPrioSecondary.Budget(100, 500, 80, 20, false), Is.EqualTo(0));
			Assert.That(TargetPrioSecondary.Budget(100, 20, 80, 60, true), Is.EqualTo(100 - (20 - 80 + 60)));
			Assert.That(TargetPrioSecondary.Budget(int.MaxValue, 0, int.MaxValue, 0, true), Is.EqualTo(int.MaxValue));
			Assert.That(TargetPrioSecondary.Budget(1, int.MaxValue, 0, int.MaxValue, true), Is.EqualTo(0));
		}

		[Test]
		public void LargeValuesDoNotOverflow()
		{
			var s = New(2, 1);
			s.Need[0] = long.MaxValue - 5;
			s.Planned[0] = long.MaxValue - 10;
			s.Volley[TargetPrioSecondary.Pair(0, 0)] = 4;
			s.Volley[TargetPrioSecondary.Pair(1, 0)] = 4;
			s.Plan();

			// remaining 5: one volley of 4 fits, the second would pass lethal; Planned + v would have wrapped.
			Assert.That(s.Assigned[0], Is.EqualTo(0));
			Assert.That(s.Assigned[1], Is.EqualTo(-1));
		}

		[Test]
		public void ACoveredOrHeldTargetTakesNothingAndAShooterWithoutAVolleyStaysFree()
		{
			var s = New(2, 2);
			s.Need[0] = 0;
			s.Volley[TargetPrioSecondary.Pair(0, 0)] = 50;
			s.Volley[TargetPrioSecondary.Pair(1, 1)] = 0;
			s.Plan();

			Assert.That(s.Assigned[0], Is.EqualTo(-1));
			Assert.That(s.Assigned[1], Is.EqualTo(-1));
		}

		[Test]
		public void TheShooterKeepsItsPreviousTargetWhenThatOneStillFits()
		{
			var s = New(1, 2);
			s.Volley[TargetPrioSecondary.Pair(0, 0)] = 100;
			s.Volley[TargetPrioSecondary.Pair(0, 1)] = 100;
			s.PreviousTargetId[0] = s.TargetId[1];
			s.Plan();

			Assert.That(s.Assigned[0], Is.EqualTo(1));
		}

		[Test]
		public void TheHigherPriorityGroupWinsThenConcentrationThenDistanceThenId()
		{
			var s = New(1, 3);
			s.TargetGroup[0] = 1;
			s.TargetGroup[1] = 0;
			s.TargetGroup[2] = 0;
			for (var j = 0; j < 3; j++)
				s.Volley[TargetPrioSecondary.Pair(0, j)] = 100;

			// group first: targets 1 and 2 (group 0); equal planned, distance of target 1 is smaller.
			s.Plan();
			Assert.That(s.Assigned[0], Is.EqualTo(1));

			// concentration: target 2 already carries planned damage.
			s = New(1, 3);
			s.TargetGroup[0] = 1;
			s.Planned[2] = 300;
			for (var j = 0; j < 3; j++)
				s.Volley[TargetPrioSecondary.Pair(0, j)] = 100;
			s.Plan();
			Assert.That(s.Assigned[0], Is.EqualTo(2));

			// distance, then the lower target id on a full tie.
			s = New(1, 2);
			s.DistSq[0] = 500;
			s.DistSq[1] = 500;
			s.Volley[TargetPrioSecondary.Pair(0, 0)] = 100;
			s.Volley[TargetPrioSecondary.Pair(0, 1)] = 100;
			s.Plan();
			Assert.That(s.Assigned[0], Is.EqualTo(0));
		}

		[Test]
		public void TheResultDoesNotDependOnTheInputOrderOfTheShooters()
		{
			// Shooters are served in ascending actor id; the same set listed in another order gives the same shooter -> target map.
			var a = New(4, 2);
			var b = New(4, 2);
			var ids = new uint[] { 104, 101, 103, 102 };
			for (var i = 0; i < 4; i++)
			{
				a.ShooterId[i] = (uint)(101 + i);
				b.ShooterId[i] = ids[i];
				for (var j = 0; j < 2; j++)
				{
					a.Volley[TargetPrioSecondary.Pair(i, j)] = 300;
					b.Volley[TargetPrioSecondary.Pair(i, j)] = 300;
				}
			}

			a.Need[0] = 700;
			a.Need[1] = 700;
			b.Need[0] = 700;
			b.Need[1] = 700;
			a.Plan();
			b.Plan();

			for (var i = 0; i < 4; i++)
			{
				var j = Array.IndexOf(ids, a.ShooterId[i]);
				Assert.That(b.Assigned[j], Is.EqualTo(a.Assigned[i]), "shooter " + a.ShooterId[i]);
			}
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInTheSixGenericBlocks()
		{
			Assert.That(AblationIds.TargetPrioSecondary, Is.EqualTo("tp_secondary"));
			var info = Source(Bots + "SquadManagerBotModuleCAInfo.TargetPrio.cs");
			Assert.That(info, Does.Contain("public readonly bool TargetPrioSecondary = false;"));
			Assert.That(info, Does.Contain("public readonly int TargetPrioSecondaryHorizonTicks = 100;"));
			var yaml = Source("packaging/ai.yaml");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, @"\n\t\tTargetPrioSecondary: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");

			var m = Source(Bots + "SquadManagerBotModuleCA.TargetPrio.cs");
			Assert.That(m, Does.Contain("internal bool TpSecondaryOn => Info.TargetPrioSecondary && TpAllocOn && !ablateTpSecondary.Off(Player, AblationIds.TargetPrioSecondary);"));
			Assert.That(m, Does.Contain("TpKnob(\"tp.sec_horizon_ticks\", Info.TargetPrioSecondaryHorizonTicks, 10, 300)"));
			Assert.That(m, Does.Contain("TargetPrioAssignReason.Secondary => \"secondary\","));
		}

		[Test]
		public void TheSecondaryPassRunsInsidePlanAllocatorAfterTheLastGroupAndOnlyWithTheRowOn()
		{
			var m = Source(Bots + "SquadManagerBotModuleCA.TargetPrio.cs");
			var open = m.IndexOf("void PlanAllocator(", StringComparison.Ordinal);
			var pass = m.IndexOf("if (secondary && free.Count > 0 && secActors.Count > 0)", StringComparison.Ordinal);
			var done = m.IndexOf("st.LastPairs = pairs;", open, StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThan(0));
			Assert.That(pass, Is.GreaterThan(open).And.LessThan(done), "the pass sits between the last group and the pair count");
			Assert.That(m, Does.Contain("var secondary = TpSecondaryOn;"));
			Assert.That(m, Does.Contain("var evaluated = PlanSecondary(st, free, budget, table, ledger, now);"), "the evaluated pairs are charged to the quota");
			Assert.That(m, Does.Contain("var budget = TargetPrioSecondary.Budget(Math.Max(1, Info.TargetPrioPairQuota), tpPairsUsed, st.AdmitCost, pairs, TpQuotaFairOn);"), "the quota is checked before any volley is computed");
			Assert.That(m, Does.Contain("for (var i = 0; i < count && evaluated < budget; i++)"));
			Assert.That(m, Does.Contain("if (budget <= 0)\n\t\t\t\treturn 0;"), "an exhausted quota ends the pass before the work");
			Assert.That(m, Does.Contain("if (i < count && sec.Assigned[i] >= 0)"));

			var state = Source(Bots + "Squads/States/StateBaseCA.cs");
			Assert.That(state, Does.Contain("[TargetPrioAssignReason.Finisher, TargetPrioAssignReason.KillSet, TargetPrioAssignReason.Partial, TargetPrioAssignReason.Secondary]"), "secondary orders go last under the action budget");

			var pure = Source(Bots + "BotModuleLogic/TargetPrioSecondary.cs");
			Assert.That(pure, Does.Contain("if (remaining <= 0 || v > remaining)"), "the minimum-overkill rule");
			Assert.That(pure, Does.Not.Contain("MarginPermille"), "the primary margin never lifts the secondary past lethal");
		}
	}
}
