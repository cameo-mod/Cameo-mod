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
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Traits;
using Refinery = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionRefineryDefence.Refinery;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ExpansionRefineryDefenceTest
	{
		static readonly (CPos Cell, int Value)[] Empty = Array.Empty<(CPos, int)>();
		static Refinery R(uint id, bool operational = true) => new(id, new CPos((int)id * 20, 10), new CPos((int)id * 20 + 1, 10), operational);

		[Test]
		public void ConstructionConditionDefersTheOperationalWindow()
		{
			Assert.That(ExpansionRefineryDefence.Operational(true, null), Is.False, "missing observer is not completed construction");
			Assert.That(ExpansionRefineryDefence.Operational(false, false), Is.False, "completed but no serviceable dock");
			Assert.That(ExpansionRefineryDefence.Operational(true, true), Is.False, "construction is incomplete");
			Assert.That(ExpansionRefineryDefence.Operational(true, false), Is.True, "observer confirms completion and dock is enabled");
			var state = new RefineryConstructionState(new RefineryConstructionStateInfo());
			var observer = ((IObservesVariables)state).GetVariableObservers().Single();
			observer.Notifier(null, new Dictionary<string, int> { ["build-incomplete"] = 1 });
			Assert.That(state.IsIncomplete, Is.True);
			var planner = new ExpansionRefineryDefence();
			Assert.That(planner.Select(new[] { R(1, !state.IsIncomplete) }, 100, 3000, 10, 600, Empty, _ => 1), Is.Null);
			observer.Notifier(null, new Dictionary<string, int> { ["build-incomplete"] = 0 });
			Assert.That(state.IsIncomplete, Is.False);
			Assert.That(planner.Select(new[] { R(1, !state.IsIncomplete) }, 101, 3000, 10, 600, Empty, _ => 1), Is.Not.Null);
		}

		[Test]
		public void OnlyOperationalUncoveredObservedThreatRequestsTheDock()
		{
			var state = new ExpansionRefineryDefence();
			var refinery = R(1);
			Assert.That(state.Select(new[] { R(1, false) }, 100, 3000, 10, 600, Empty, _ => 100), Is.Null);
			Assert.That(state.Select(new[] { refinery }, 200, 3000, 10, 600, Empty, _ => 0), Is.Null);
			Assert.That(state.Select(new[] { refinery }, 201, 3000, 10, 600, Empty,
				c => c == refinery.Approach ? 100 : 0)?.Cell, Is.EqualTo(refinery.Approach));
			Assert.That(state.Select(new[] { refinery }, 202, 3000, 10, 600,
				new[] { (refinery.Approach, 600) }, _ => 100), Is.Null);
		}

		[Test]
		public void RepeatedFailuresAndOperationalWindowAreBounded()
		{
			var state = new ExpansionRefineryDefence();
			var r = R(1);
			Assert.That(state.Select(new[] { r }, 100, 3000, 10, 600, Empty, _ => 1)?.Id, Is.EqualTo(1));
			state.Failed(1, 100, 10);
			Assert.That(state.Select(new[] { r }, 109, 3000, 10, 600, Empty, _ => 1), Is.Null);
			Assert.That(state.Select(new[] { r }, 110, 3000, 10, 600, Empty, _ => 1), Is.Not.Null);
			state.Failed(1, 110, 10);
			state.Failed(1, 120, 10);
			Assert.That(state.Select(new[] { r }, 130, 3000, 10, 600, Empty, _ => 1), Is.Null);
			var next = R(2);
			Assert.That(state.Select(new[] { r, next }, 131, 3000, 10, 600, Empty, _ => 1)?.Id, Is.EqualTo(2));
			Assert.That(state.Select(new[] { r, next }, 3131, 3000, 10, 600, Empty, _ => 1), Is.Null);
		}

		[Test]
		public void DisabledDockDoesNotResetTheOperationalWindow()
		{
			var state = new ExpansionRefineryDefence();
			Assert.That(state.Select(new[] { R(1) }, 100, 10, 10, 600, Empty, _ => 0), Is.Null);
			Assert.That(state.Select(new[] { R(1, false) }, 105, 10, 10, 600, Empty, _ => 1), Is.Null);
			Assert.That(state.Select(new[] { R(1) }, 110, 10, 10, 600, Empty, _ => 1), Is.Null);
		}

		[Test]
		public void MultipleDocksShareTheRefineryFailureBudget()
		{
			var state = new ExpansionRefineryDefence();
			var first = R(1);
			var second = first with { Approach = new CPos(25, 10) };
			var docks = new[] { second, first };
			Assert.That(state.Select(docks, 100, 3000, 10, 600, Empty, c => c == second.Approach ? 1 : 0)?.Cell,
				Is.EqualTo(second.Approach));
			state.Failed(1, 100, 1);
			state.Failed(1, 100, 1);
			state.Failed(1, 100, 1);
			Assert.That(state.Select(docks, 101, 3000, 10, 600, Empty, _ => 1), Is.Null);
		}

		[Test]
		public void CancellationWaitsThenBacksOffAndCanRetry()
		{
			var state = new ExpansionRefineryDefence();
			var claim = new ExpansionDefenceClaim();
			var r = R(1);
			Assert.That(state.Select(new[] { r }, 100, 3000, 10, 600, Empty, _ => 1), Is.Not.Null);
			Assert.That(claim.Begin(1, r.Approach, "def", false), Is.True);
			Assert.That(claim.Reconcile(100, 10, true, false, true), Is.EqualTo(ExpansionDefenceClaim.Result.Hold));
			Assert.That(claim.Reconcile(101, 10, true, false, false), Is.EqualTo(ExpansionDefenceClaim.Result.Hold));
			Assert.That(claim.Reconcile(111, 10, true, false, false), Is.EqualTo(ExpansionDefenceClaim.Result.Failed));
			state.Failed(1, 111, 10);
			Assert.That(state.Select(new[] { r }, 120, 3000, 10, 600, Empty, _ => 1), Is.Null);
			Assert.That(state.Select(new[] { r }, 121, 3000, 10, 600, Empty, _ => 1), Is.Not.Null);
		}

		[Test]
		public void SiblingElsewhereNeverSatisfiesTheSiteAndQueuedWorkSuppressesDuplicates()
		{
			var claim = new ExpansionDefenceClaim();
			var site = R(1).Approach;
			var elsewhere = new[] { (new CPos(100, 100), 600) };
			Assert.That(ExpansionRefineryDefence.Covered(site, 10, 600, elsewhere), Is.False);
			Assert.That(claim.Begin(1, site, "def", true), Is.False);
			Assert.That(claim.Begin(1, site, "def", false), Is.True);
			Assert.That(claim.Begin(1, site, "def", false), Is.False);
			Assert.That(claim.Reconcile(100, 10, true, false, true), Is.EqualTo(ExpansionDefenceClaim.Result.Hold));
			Assert.That(claim.Reconcile(1000, 10, true, false, true), Is.EqualTo(ExpansionDefenceClaim.Result.Hold));
			Assert.That(claim.Active, Is.True);
			Assert.That(claim.Reconcile(1001, 10, true, false, false), Is.EqualTo(ExpansionDefenceClaim.Result.Hold));
			Assert.That(claim.Reconcile(1011, 10, true, false, false), Is.EqualTo(ExpansionDefenceClaim.Result.Failed));
		}

		[Test]
		public void LateLandingOrSiblingAtTheSiteSatisfiesTheObjective()
		{
			var claim = new ExpansionDefenceClaim();
			var site = R(1).Approach;
			Assert.That(claim.Begin(1, site, "def", false), Is.True);
			Assert.That(claim.Reconcile(100, 10, true, false, false), Is.EqualTo(ExpansionDefenceClaim.Result.Hold));
			var atSite = new[] { (site, 600) };
			var covered = ExpansionRefineryDefence.Covered(site, 10, 600, atSite);
			Assert.That(covered, Is.True);
			Assert.That(claim.Reconcile(105, 10, true, covered, true), Is.EqualTo(ExpansionDefenceClaim.Result.Covered));
			Assert.That(claim.Active, Is.False);
			Assert.That(claim.Begin(2, R(2).Approach, "def", true), Is.False);
			Assert.That(claim.Begin(1, site, "def", false), Is.True);
			Assert.That(claim.Reconcile(200, 10, true, false, false), Is.EqualTo(ExpansionDefenceClaim.Result.Hold));
			Assert.That(claim.Reconcile(209, 10, true, covered, false), Is.EqualTo(ExpansionDefenceClaim.Result.Covered));
			Assert.That(claim.Begin(1, site, "def", false), Is.True);
			Assert.That(claim.Reconcile(210, 10, false, false, true), Is.EqualTo(ExpansionDefenceClaim.Result.Gone));
			Assert.That(claim.Active, Is.False);
			Assert.That(claim.Begin(2, R(2).Approach, "other_def", false), Is.True);
		}

		[Test]
		public void SustainedDisabledNonReadyWorkAllowsOnlyOneRecovery()
		{
			var state = new ExpansionDefenceRecovery();
			var old = new object();
			var queued = new HashSet<object> { old };
			var work = new[] { new ExpansionDefenceRecovery.Work(old, false, false, 40, 50, 0, true) };
			Assert.That(state.Observe("def", work, 100, 10, queued.Contains).MayStart, Is.False);
			Assert.That(state.Observe("def", work, 109, 10, queued.Contains).MayStart, Is.False);
			var afterGrace = state.Observe("def", work, 110, 10, queued.Contains);
			Assert.That(afterGrace.MayStart && afterGrace.Recovery, Is.True);
			state.StartedRecovery("def");
			Assert.That(state.Observe("def", work, 120, 10, queued.Contains).MayStart, Is.False);
			Assert.That(state.Observe("def", Array.Empty<ExpansionDefenceRecovery.Work>(), 121, 10, queued.Contains).MayStart,
				Is.False, "out-of-world is not proof the old item left its queue");
			queued.Clear();
			Assert.That(state.Observe("def", Array.Empty<ExpansionDefenceRecovery.Work>(), 122, 10, queued.Contains).MayStart, Is.True);
		}

		[Test]
		public void ReenableOrProgressDuringGraceResetsTheStallWindow()
		{
			var state = new ExpansionDefenceRecovery();
			var id = new object();
			var queued = new HashSet<object> { id };
			var stopped = new ExpansionDefenceRecovery.Work(id, false, false, 40, 50, 0, true);
			state.Observe("def", new[] { stopped }, 100, 10, queued.Contains);
			Assert.That(state.Observe("def", new[] { stopped with { Enabled = true } }, 109, 10, queued.Contains).SuppressCurrent, Is.True);
			Assert.That(state.Observe("def", new[] { stopped }, 110, 10, queued.Contains).MayStart, Is.False);
			var progressed = stopped with { RemainingTime = 39 };
			Assert.That(state.Observe("def", new[] { progressed }, 119, 10, queued.Contains).MayStart, Is.False);
			Assert.That(state.Observe("def", new[] { progressed }, 128, 10, queued.Contains).MayStart, Is.False);
			Assert.That(state.Observe("def", new[] { progressed }, 129, 10, queued.Contains).Recovery, Is.True);
		}

		[Test]
		public void EnabledOrReadyWorkSuppressesAndLateReenableCannotCreateAnotherRecovery()
		{
			var state = new ExpansionDefenceRecovery();
			var id = new object();
			var queued = new HashSet<object> { id };
			var stopped = new ExpansionDefenceRecovery.Work(id, false, false, 10, 0, 0, true);
			state.Observe("def", new[] { stopped }, 0, 10, queued.Contains);
			Assert.That(state.Observe("def", new[] { stopped }, 10, 10, queued.Contains).Recovery, Is.True);
			state.StartedRecovery("def");
			Assert.That(state.Observe("def", new[] { stopped with { Enabled = true } }, 11, 10, queued.Contains).SuppressCurrent, Is.True);
			Assert.That(state.Observe("def", new[] { stopped with { Ready = true } }, 12, 10, queued.Contains).MayStart, Is.False);
			state.Observe("def", new[] { stopped }, 13, 10, queued.Contains);
			Assert.That(state.Observe("def", new[] { stopped }, 23, 10, queued.Contains).MayStart, Is.False);
		}

		[Test]
		public void CandidateScanIsBoundedAndRotatesDeterministically()
		{
			var state = new ExpansionRefineryDefence();
			var refs = Enumerable.Range(1, 10).Reverse().Select(i => R((uint)i)).ToArray();
			var calls = 0;
			int Threat(CPos c) { calls++; return c.X == 181 ? 1 : 0; }
			Assert.That(state.Select(refs, 100, 3000, 10, 600, Empty, Threat), Is.Null);
			Assert.That(calls, Is.LessThanOrEqualTo(16));
			Assert.That(state.Select(refs, 101, 3000, 10, 600, Empty, Threat)?.Id, Is.EqualTo(9));
		}
	}
}
