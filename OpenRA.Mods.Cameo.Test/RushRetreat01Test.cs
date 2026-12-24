// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// RUSH_RETREAT_01 (rank 602): the infantry rush asks the attack state's losing test in the hit state. The decision is three existing answers
	// (losing test with its combat vetoes, aggression hold, breaker deferral); the call site and its place before the orders are pinned in the source.
	[TestFixture]
	public class RushRetreat01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text.Substring(start, end - start);
		}

		static string HitState() => Section(Source("mods/CA/Traits/BotModules/Squads/States/GroundStatesCA.cs"),
			"class GuerrillaUnitsHitState", "class GuerrillaUnitsRunState");

		[Test]
		public void ALosingRushLeaves()
		{
			Assert.That(RushRetreatCA.Leaves(true, false, false), Is.True);
			Assert.That(RushRetreatCA.Branch(true, true, true, false, false), Is.EqualTo("flee_entered"));
		}

		[Test]
		public void AWinningRushStays()
		{
			Assert.That(RushRetreatCA.Leaves(false, false, false), Is.False);
			Assert.That(RushRetreatCA.Branch(true, false, false, false, false), Is.EqualTo("predictor_stay"));
			Assert.That(RushRetreatCA.Branch(false, false, false, false, false), Is.EqualTo("no_strength_check"));
		}

		[Test]
		public void AVetoKeepsTheRushInTheFight()
		{
			// A combat veto shows as a losing estimate without a flee; the aggression hold and the breaker deferral cancel a flee as in the attack state.
			Assert.That(RushRetreatCA.Branch(true, true, false, false, false), Is.EqualTo("veto_flee"));
			Assert.That(RushRetreatCA.Leaves(true, true, false), Is.False);
			Assert.That(RushRetreatCA.Branch(true, true, true, true, false), Is.EqualTo("aggression_hold"));
			Assert.That(RushRetreatCA.Leaves(true, false, true), Is.False);
			Assert.That(RushRetreatCA.Branch(true, true, true, false, true), Is.EqualTo("stalemate_defer"));
		}

		[Test]
		public void EveryVisitOfTheHitStateAsksBeforeAnyAttackOrder()
		{
			// Re-entry: the hit state is entered from the march and from the two-visit run. Each visit asks first, so a squad that is still losing
			// leaves again without a new attack order, and one whose fight looks good by the same test goes on. The Flee state is the exit.
			var hit = HitState();
			var gate = hit.IndexOf("\t\t\tif (!hitAndRun && !cannotRetaliate && RushLeaves(owner))\n\t\t\t{\n"
				+ "\t\t\t\towner.FuzzyStateMachine.ChangeState(owner, new GroundUnitsFleeStateCA(), true);\n\t\t\t\treturn;\n\t\t\t}\n", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0), "the rush flight changes to the Flee state and returns");
			Assert.That(gate, Is.LessThan(hit.IndexOf("tryAttack++;", StringComparison.Ordinal)));
			Assert.That(gate, Is.LessThan(hit.IndexOf("new GuerrillaUnitsRunState()", StringComparison.Ordinal)));
			Assert.That(gate, Is.LessThan(hit.IndexOf("TargetPrioIssue(", StringComparison.Ordinal)));
			Assert.That(gate, Is.LessThan(hit.IndexOf("QueueDeduped(", StringComparison.Ordinal)));
		}

		[Test]
		public void TheSharedWithdrawalAndTheLegacyBranchKeepTheirPlaces()
		{
			// Fast raiders (HIT_AND_RUN_02) are handled first and return; the rush flight sits between that return and the legacy cannot-retaliate branch.
			var hit = HitState();
			var shared = hit.IndexOf("if (hitAndRun && HitAndRunWithdrawState02.Handle(owner, owner.SquadManager.HitAndRun02Observe(owner, cannotRetaliate, false)))\n\t\t\t\treturn;\n",
				StringComparison.Ordinal);
			var gate = hit.IndexOf("if (!hitAndRun && !cannotRetaliate && RushLeaves(owner))", StringComparison.Ordinal);
			var legacy = hit.IndexOf("\t\t\tif (!hitAndRun && cannotRetaliate)\n\t\t\t\towner.FuzzyStateMachine.ChangeState(owner, new GroundUnitsFleeStateCA(), true);\n",
				StringComparison.Ordinal);
			Assert.That(shared, Is.GreaterThan(0));
			Assert.That(gate, Is.GreaterThan(shared));
			Assert.That(legacy, Is.GreaterThan(gate));
			Assert.That(legacy, Is.LessThan(hit.IndexOf("tryAttack++;", StringComparison.Ordinal)));
		}

		[Test]
		public void TheGateIsTheAttackStatesRuleForTheRushSquadOnly()
		{
			var body = Section(HitState(), "bool RushLeaves(SquadCA owner)", "\n\t\t}\n");
			Assert.That(body, Does.Contain("{\n\t\t\tvar manager = owner.SquadManager;\n\t\t\tif (!manager.RushRetreatApplies(owner))\n\t\t\t\treturn false;\n"));
			var losing = body.IndexOf("var losing = ShouldFlee(owner);", StringComparison.Ordinal);
			var held = body.IndexOf("var held = losing && AggressionHolds(owner);", StringComparison.Ordinal);
			var deferred = body.IndexOf("var deferred = losing && !held && manager.StalemateDefersRetreat(owner, RushRetreatCA.Site);", StringComparison.Ordinal);
			Assert.That(losing, Is.GreaterThan(0));
			Assert.That(held, Is.GreaterThan(losing));
			Assert.That(deferred, Is.GreaterThan(held));
			Assert.That(body, Does.Contain("if (!RushRetreatCA.Leaves(losing, held, deferred))\n\t\t\t\treturn false;\n"));
		}

		[Test]
		public void TheRowIsWrittenOnABranchChangeAndCapped()
		{
			Assert.That(RushRetreatCA.RowDue(null, "predictor_stay", 0, RushRetreatCA.RowCap), Is.True);
			Assert.That(RushRetreatCA.RowDue("predictor_stay", "predictor_stay", 1, RushRetreatCA.RowCap), Is.False);
			Assert.That(RushRetreatCA.RowDue("predictor_stay", "flee_entered", 1, RushRetreatCA.RowCap), Is.True);
			Assert.That(RushRetreatCA.RowDue("predictor_stay", "flee_entered", RushRetreatCA.RowCap, RushRetreatCA.RowCap), Is.False);
		}
	}
}
