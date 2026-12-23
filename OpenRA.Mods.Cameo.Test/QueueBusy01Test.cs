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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// QUEUE-BUSY-01 (playtest 12-09, USER: the building queue should never stay empty): an empty queue with cash, space and an unlimited candidate gets an item on the same sweep;
	// the only valid empty reasons are cash_starved, no_legal_space and limit_reached, anything else is bug_other with its gate named.
	[TestFixture]
	public sealed class QueueBusy01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Planned() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");

		static QueueBusyCA.Candidate C(string name, bool first, int cost) => new(name, first, cost);

		[Test]
		public void AnEmptyQueueWithCashSpaceAndAnUnlimitedCandidateGetsAnItem()
		{
			var candidates = new[] { C("powr", false, 300), C("proc", false, 1400), C("barr", true, 400) };

			// Everything is feasible: the cheapest first copy.
			Assert.That(QueueBusyCA.Pick(null, candidates, _ => true), Is.EqualTo("barr"));

			// The first copy is at its limit: the next candidate still gets picked, the queue is not left empty.
			Assert.That(QueueBusyCA.Pick(null, candidates, n => n != "barr"), Is.EqualTo("powr"));
		}

		[Test]
		public void TheMcvPrerequisiteWantComesFirstWhenFeasible()
		{
			var candidates = new[] { C("barr", true, 400), C("fix", true, 1000) };
			Assert.That(QueueBusyCA.Pick("fix", candidates, _ => true), Is.EqualTo("fix"));

			// An infeasible want (cash, ban, limit) never blocks the rest.
			Assert.That(QueueBusyCA.Pick("fix", candidates, n => n != "fix"), Is.EqualTo("barr"));
		}

		[Test]
		public void TheRescueOrderIsFirstCopiesCheapestThenTheRestAndNeverRandom()
		{
			var candidates = new[] { C("b", false, 100), C("c", true, 500), C("a", true, 500), C("d", true, 200) };
			Assert.That(QueueBusyCA.Order(null, candidates), Is.EqualTo(new[] { "d", "a", "c", "b" }));
			Assert.That(QueueBusyCA.Order("c", candidates), Is.EqualTo(new[] { "c", "d", "a", "b" }));
		}

		[Test]
		public void NothingFeasibleReturnsNullSoTheCallerLogsWhy()
		{
			Assert.That(QueueBusyCA.Pick(null, new[] { C("a", true, 1) }, _ => false), Is.Null);
			Assert.That(QueueBusyCA.Pick(null, Array.Empty<QueueBusyCA.Candidate>(), _ => true), Is.Null);
		}

		[Test]
		public void AnEmptyQueueIsClassifiedAsExactlyOneOfThreeReasonsOrBugOther()
		{
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 2, 1, 1, 0, 0, null)), Is.EqualTo((QueueBusyCA.CashStarved, (string)null)));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 3, 0, 1, 0, null)), Is.EqualTo((QueueBusyCA.NoLegalSpace, (string)null)));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 4, 0, 0, null)), Is.EqualTo((QueueBusyCA.LimitReached, (string)null)));

			// A delay only excludes its item: all candidates delayed is not a valid reason, it is named.
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 0, 2, 0, null)), Is.EqualTo((QueueBusyCA.BugOther, "all_delayed")));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 0, 0, 0, null)), Is.EqualTo((QueueBusyCA.BugOther, "no_candidate")));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 1, 0, 0, 1, "ref2_holds")), Is.EqualTo((QueueBusyCA.BugOther, "ref2_holds")));

			// A feasible candidate left unstarted is a bug, whatever else is blocked.
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(1, 5, 5, 5, 0, 0, null)), Is.EqualTo((QueueBusyCA.BugOther, "rescue_missed_feasible")));
		}

		[Test]
		public void AnEconomyHeldSweepIsNoJustifiedItemNotABug()
		{
			// PROD-FIX-02 E (Orchestrator 12-14): the economy state holds what could start = econ_hold_no_justified_item; space and limits rank below it.
			Assert.That(QueueBusyCA.EconHoldNoJustifiedItem, Is.EqualTo("econ_hold_no_justified_item"));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 1, 1, 1, 0, null, 2)), Is.EqualTo((QueueBusyCA.EconHoldNoJustifiedItem, (string)null)));
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 1, 0, 0, 0, 0, null, 2)).Reason, Is.EqualTo(QueueBusyCA.CashStarved), "cash still ranks first");
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(0, 0, 0, 0, 0, 1, "ref2_holds", 2)), Is.EqualTo((QueueBusyCA.BugOther, "ref2_holds")), "a real bug is still named");
			Assert.That(QueueBusyCA.Classify(new QueueBusyCA.Counts(1, 0, 0, 0, 0, 0, null, 2)).Gate, Is.EqualTo("rescue_missed_feasible"));
		}

		[Test]
		public void ThePlacementLatchStopsAPickOnlyWithTheRowOff()
		{
			Assert.That(QueueBusyCA.LatchStopsPick(false, 3, 3), Is.True, "row off: the old latch");
			Assert.That(QueueBusyCA.LatchStopsPick(true, 3, 3), Is.False, "row on: never");
			Assert.That(QueueBusyCA.LatchStopsPick(false, 2, 3), Is.False);
		}

		[Test]
		public void TheRescueRunsInTheSamePlannedSweepBeforeAnyEmptyReturn()
		{
			var p = Planned();
			var none = p.IndexOf("if (pick.IsNone)", StringComparison.Ordinal);
			var rescue = p.IndexOf("QueueBusyRescue(queue, buildable, power, snapshot, law)", StringComparison.Ordinal);
			var admit = p.IndexOf("if (!AdmitPlanned(bot, queue, item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))", StringComparison.Ordinal);
			Assert.That(none, Is.GreaterThan(0));
			Assert.That(rescue, Is.GreaterThan(none));
			Assert.That(admit, Is.GreaterThan(rescue), "the rescued item is admitted by the same tail, in the same call");
			Assert.That(p, Does.Contain("QueueBusyLogEmpty(queue, buildable, snapshot);"));
		}

		[Test]
		public void TheRescueUsesThePlannersFeasibilityAndNeverSkipsDelaysOrLimits()
		{
			var r = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.QueueBusy01.cs");
			Assert.That(r, Does.Contain("PipelineFeasible(queue, names, power, snapshot"));
			Assert.That(r, Does.Contain("PipelineTryClaim(queue, law, a)"));
			Assert.That(r, Does.Contain("law.WantedMcvPrerequisite"));
			Assert.That(r, Does.Not.Contain("BotRng"));

			// BuildingDelays and BuildingLimits live inside PipelineBasicFeasible, which PipelineFeasible calls; the rescue must not copy or bypass them.
			var p = Planned();
			var basic = p.IndexOf("bool PipelineBasicFeasible", StringComparison.Ordinal);
			Assert.That(p.IndexOf("BuildingStillDelayed(name)", basic, StringComparison.Ordinal), Is.GreaterThan(basic));
			Assert.That(p.IndexOf("TryGetBuildingLimit(name, out var limit)", basic, StringComparison.Ordinal), Is.GreaterThan(basic));
			Assert.That(r, Does.Not.Contain("BuildingDelays.Remove"));
		}

		[Test]
		public void TheLogTopicAndTheRowAreArmed()
		{
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.QueueBusy01.cs"), Does.Contain("new(\"queue_empty\")"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("QueueBusy: true"));
			Assert.That(AblationIds.QueueBusy01, Is.EqualTo("queue_busy_01"));
		}
	}
}
