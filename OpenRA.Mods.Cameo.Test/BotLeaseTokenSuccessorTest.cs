#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// UBA-CORE-01b: the four findings of R_LEASE_MERGE_01 (Terra) plus the order of operations of the order gate (USER handoff section 8).
	[TestFixture]
	public sealed class BotLeaseTokenSuccessorTest
	{
		const string Squad = "SquadManagerBotModuleCA";
		const string Protection = "ProtectionBotModule";
		const string Harvester = "HarvesterBotModuleCA";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), "missing " + from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), "missing " + to);
			return text[a..b];
		}

		// ---- finding 1: transfer names the expected owner and token

		[Test]
		public void F1_ADelayedTransferOfTheOldOwnerCannotOverwriteANewerLease()
		{
			var t = new BotLeaseTable<int>(true);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var oldToken);
			var current = t.Transfer(1, Protection, BotLeasePurpose.Mission, 20, 0); // B took the unit

			Assert.That(t.Transfer(1, Squad, oldToken, Harvester, BotLeasePurpose.Harvest, 30, 0), Is.EqualTo(0), "A's delayed request is refused");
			Assert.That(t.LeaseOf(1, 31)?.Owner, Is.EqualTo(Protection));
			Assert.That(t.LeaseOf(1, 31)?.Token, Is.EqualTo(current));

			// The same owner type, an old token: also refused (B handed to B again).
			var again = t.Transfer(1, Protection, BotLeasePurpose.Mission, 40, 0);
			Assert.That(t.Transfer(1, Protection, current, Harvester, BotLeasePurpose.Harvest, 50, 0), Is.EqualTo(0), "right owner, stale token");
			Assert.That(t.LeaseOf(1, 51)?.Token, Is.EqualTo(again));

			var handed = t.Transfer(1, Protection, again, Harvester, BotLeasePurpose.Harvest, 60, 0);
			Assert.That(handed, Is.GreaterThan(again));
			Assert.That(t.LeaseOf(1, 61)?.Owner, Is.EqualTo(Harvester));
		}

		[Test]
		public void F1_TokenZeroIsRefusedWhenEnforcedAndAFreeKeyIsNeverCreatedByATransfer()
		{
			var t = new BotLeaseTable<int>(true);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var g);

			Assert.That(t.Transfer(1, Squad, 0, Protection, BotLeasePurpose.Mission, 20, 0), Is.EqualTo(0), "no token, no handoff");
			Assert.That(t.Transfer(9, Squad, g, Protection, BotLeasePurpose.Mission, 20, 0), Is.EqualTo(0), "a free key is not handed over");
			Assert.That(t.Count, Is.EqualTo(1));

			t.TryClaim(2, Squad, BotLeasePurpose.Squad, 10, 50, out var expiring);
			Assert.That(t.Transfer(2, Squad, expiring, Protection, BotLeasePurpose.Mission, 200, 0), Is.EqualTo(0), "an expired lease is not handed over either");
		}

		[Test]
		public void F1_WithTokensOffOnlyTheOwnerIsCompared()
		{
			var t = new BotLeaseTable<int>(false);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out _);
			Assert.That(t.Transfer(1, Squad, 0, Protection, BotLeasePurpose.Mission, 20, 0), Is.GreaterThan(0), "switch off: the old behaviour");
			Assert.That(t.Transfer(1, Squad, 0, Harvester, BotLeasePurpose.Harvest, 30, 0), Is.EqualTo(0), "but the wrong expected owner is refused in every mode");
		}

		// ---- finding 2: no zero wildcard on the token-required paths

		[Test]
		public void F2_TokenRequiredReleaseWithoutATokenFailsClosedWhenEnforced()
		{
			var t = new BotLeaseTable<int>(true);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var g);

			Assert.That(t.Release(1, Squad, 0, 20), Is.False, "token 0 is not a wildcard");
			Assert.That(t.LeaseOf(1, 21), Is.Not.Null);
			Assert.That(t.Release(1, Squad, g, 22), Is.True);
		}

		[Test]
		public void F2_McvLeaseBookHasNoZeroWildcardAnyMore()
		{
			var book = new McvLeaseBook();
			book.Grant(7, 2, new CPos(10, 10), new CPos(1, 1), 100, 5);
			Assert.That(book.Release(7, 0), Is.False, "a stamped grant is not released by a tokenless caller");
			Assert.That(book.Release(7, 4), Is.False);
			Assert.That(book.Release(7, 5), Is.True);

			book.Grant(8, 1, new CPos(5, 5), new CPos(1, 1), 300); // unstamped
			Assert.That(book.Release(8, 5), Is.False, "a token against an unstamped grant");
			Assert.That(book.Release(8, 0), Is.True, "0 matches only an unstamped grant");
		}

		[Test]
		public void F2_TheExpansionMcvLeaseCarriesTheTokenItJustReadOnBothPaths()
		{
			var fake = new RecordingLeases { Held = new BotLease("BaseBuilderBotModuleCA", BotLeasePurpose.McvExpansion, 1, 100, 7) };
			Assert.That(ExpansionMcvLease.Acquire(fake, null, 50), Is.True);
			Assert.That(fake.Calls, Is.EqualTo(new[] { "TransferLease(BaseBuilderBotModuleCA,7->" + ExpansionMcvLease.IssuerOwner + ")" }));

			fake.Calls.Clear();
			fake.Held = new BotLease(ExpansionMcvLease.IssuerOwner, BotLeasePurpose.McvExpansion, 1, 100, 9);
			ExpansionMcvLease.Release(fake, null);
			Assert.That(fake.Calls, Is.EqualTo(new[] { "Release(" + ExpansionMcvLease.IssuerOwner + ",9)" }));
		}

		// ---- finding 3: one identity, Serial and Generation can no longer diverge

		[Test]
		public void F3_APurposeChangeRenewsTheSerialAndTheGenerationTogether()
		{
			var t = new BotLeaseTable<int>(true);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var g1);
			var first = t.LeaseOf(1, 11).Value;
			Assert.That(first.Serial, Is.EqualTo(first.Generation).And.EqualTo(g1));

			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 20, 0, out _); // renewal: the same lease
			Assert.That(t.LeaseOf(1, 21).Value.Serial, Is.EqualTo(first.Serial));
			Assert.That(t.LeaseOf(1, 21).Value.AcquiredTick, Is.EqualTo(10));

			t.TryClaim(1, Squad, BotLeasePurpose.Mission, 30, 0, out var g2); // a new mission
			var second = t.LeaseOf(1, 31).Value;
			Assert.That(g2, Is.Not.EqualTo(g1));
			Assert.That(second.Serial, Is.EqualTo(g2), "the conflict tally key moves with the generation");
			Assert.That(second.Serial, Is.Not.EqualTo(first.Serial));
			Assert.That(second.AcquiredTick, Is.EqualTo(30), "a new mission is a new lease: its own acquisition tick");
		}

		// ---- finding 4: the counter cannot wrap

		[Test]
		public void F4_ExhaustionFailsClosedAndNeverRepeatsOrIssuesZero()
		{
			var t = new BotLeaseTable<int>(true, long.MaxValue - 2);
			Assert.That(t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var a), Is.True);
			Assert.That(t.TryClaim(2, Squad, BotLeasePurpose.Squad, 10, 0, out var b), Is.True);
			Assert.That((a, b), Is.EqualTo((long.MaxValue - 1, long.MaxValue)));
			Assert.That(t.TokensExhausted, Is.True);

			Assert.That(t.TryClaim(3, Squad, BotLeasePurpose.Squad, 10, 0, out var none), Is.False, "no new lease without a fresh token");
			Assert.That(none, Is.EqualTo(0));
			Assert.That(t.TryClaim(1, Squad, BotLeasePurpose.Squad, 20, 0, out var renewed), Is.True, "a renewal needs no new token");
			Assert.That(renewed, Is.EqualTo(a));
			Assert.That(t.TryClaim(1, Squad, BotLeasePurpose.Mission, 21, 0, out _), Is.False, "a purpose change is a new lease");

			Assert.That(t.Preempt(1, Protection, BotLeasePurpose.Emergency, 30, 0), Is.Null);
			Assert.That(t.Transfer(1, Protection, BotLeasePurpose.Mission, 30, 0), Is.EqualTo(0));
			Assert.That(t.Transfer(1, Squad, a, Protection, BotLeasePurpose.Mission, 30, 0), Is.EqualTo(0));
			Assert.That(t.LeaseOf(1, 31)?.Owner, Is.EqualTo(Squad), "nothing changed");
			Assert.That(t.LeaseOf(1, 31)?.Token, Is.EqualTo(a));
		}

		// ---- order of operations at the order gate

		sealed class Trace
		{
			public readonly List<string> Steps = new();
		}

		static BotDispatchResult Run(Trace trace, bool dies, bool budget, bool unchanged, bool diesAfterReeval = false)
		{
			var evaluations = 0;
			return BotOrderDispatch.Run(
				() => { trace.Steps.Add("evaluate"); return ++evaluations; },
				plan => dies && plan == 1 || diesAfterReeval && plan == 2,
				plan => { trace.Steps.Add("revalidate"); return unchanged; },
				() => { trace.Steps.Add("budget"); return budget; },
				plan => trace.Steps.Add("commit"),
				plan => trace.Steps.Add("dispatch"),
				plan => trace.Steps.Add("record"));
		}

		[Test]
		public void Gate_AnIssuedOrderRunsEvaluateBudgetRevalidateCommitDispatchRecordInThatOrder()
		{
			var trace = new Trace();
			Assert.That(Run(trace, false, true, true), Is.EqualTo(BotDispatchResult.Issued));
			Assert.That(trace.Steps, Is.EqualTo(new[] { "evaluate", "budget", "revalidate", "commit", "dispatch", "record" }));
		}

		[Test]
		public void Gate_ADeferredOrderChangesNothingAtAll()
		{
			var trace = new Trace();
			Assert.That(Run(trace, false, false, true), Is.EqualTo(BotDispatchResult.Deferred));
			Assert.That(trace.Steps, Is.EqualTo(new[] { "evaluate", "budget" }), "no revalidation, no commit, no dispatch, no record");
		}

		[Test]
		public void Gate_ARefusedOrderIsRecordedButNeverBudgetedCommittedOrDispatched()
		{
			var trace = new Trace();
			Assert.That(Run(trace, true, true, true), Is.EqualTo(BotDispatchResult.Refused));
			Assert.That(trace.Steps, Is.EqualTo(new[] { "evaluate", "record" }));
		}

		[Test]
		public void Gate_AHolderThatMovedAfterTheBudgetIsJudgedAgainBeforeAnyCommit()
		{
			var trace = new Trace();
			Assert.That(Run(trace, false, true, false), Is.EqualTo(BotDispatchResult.Issued));
			Assert.That(trace.Steps, Is.EqualTo(new[] { "evaluate", "budget", "revalidate", "evaluate", "commit", "dispatch", "record" }));

			trace = new Trace();
			Assert.That(Run(trace, false, true, false, diesAfterReeval: true), Is.EqualTo(BotDispatchResult.Refused));
			Assert.That(trace.Steps, Is.EqualTo(new[] { "evaluate", "budget", "revalidate", "evaluate", "record" }), "judged against the new holder it dies: no commit");
		}

		[Test]
		public void Gate_AnEmergencyOrderDeferredTwiceKeepsTheHolderAndCountsNothingUntilItIsIssued()
		{
			var table = new BotLeaseTable<int>(true);
			var gate = new BotOrderGate<int>();
			table.TryClaim(1, Harvester, BotLeasePurpose.Harvest, 10, 0, out var heldToken);
			var emergency = new HashSet<string> { Squad };
			var budgetAvailable = false;

			BotDispatchResult Attempt() => BotOrderDispatch.Run(
				() =>
				{
					var l = table.LeaseOf(1, 20).Value;
					return (Holder: l.Owner, Token: l.Token, Verdict: BotOrderGate<int>.Decide(Squad, l.Owner, true, true, emergency));
				},
				plan => plan.Verdict == BotOrderVerdict.Refuse,
				plan => table.LeaseOf(1, 20) is BotLease l && l.Owner == plan.Holder && l.Token == plan.Token,
				() => budgetAvailable,
				plan => { if (plan.Verdict == BotOrderVerdict.Preempt) table.Preempt(1, Squad, BotLeasePurpose.Emergency, 20, 500); },
				plan => { },
				plan => gate.Judge(Squad, plan.Holder, true, true, emergency));

			Assert.That(Attempt(), Is.EqualTo(BotDispatchResult.Deferred));
			Assert.That(Attempt(), Is.EqualTo(BotDispatchResult.Deferred));
			Assert.That(table.LeaseOf(1, 21)?.Owner, Is.EqualTo(Harvester), "the holder was not preempted by a deferred order");
			Assert.That(table.LeaseOf(1, 21)?.Token, Is.EqualTo(heldToken));
			Assert.That(gate.Preempted, Is.EqualTo(0), "no counter moved");

			budgetAvailable = true;
			Assert.That(Attempt(), Is.EqualTo(BotDispatchResult.Issued));
			Assert.That(table.LeaseOf(1, 21)?.Owner, Is.EqualTo(Squad), "preempted exactly once, when the order was issued");
			Assert.That(gate.Preempted, Is.EqualTo(1));
		}

		[Test]
		public void Gate_TheModularBotUsesTheTwoPhaseFlowAndEvaluationNeverMutates()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");

			var drain = Section(bot, "void DrainOrders()", "// STAGGER-ENG-01 (Opus ruling)");
			Assert.That(drain, Does.Contain("GateAndDispatch(item)"));
			Assert.That(drain, Does.Not.Contain("GateOrder("));
			Assert.That(drain, Does.Not.Contain("world.IssueOrder"), "dispatch happens inside the flow, after commit");

			var evaluate = Section(bot, "GatePlan GateEvaluate(", "bool GateHoldersUnchanged(");
			foreach (var mutation in new[] { "Preempt(", "gate.Judge(", "NoteIssued(", "RecordLeaseConflict(", "Forget(", "IssueOrder(", "TryConsumeActions" })
				Assert.That(evaluate, Does.Not.Contain(mutation), "evaluation is pure: " + mutation);

			var commit = Section(bot, "void GateCommitLeases(", "void GateRecord(");
			Assert.That(commit, Does.Contain("leases.Preempt("));
			Assert.That(commit, Does.Not.Contain("gate.Judge("), "counters belong to the record step");

			var flow = Section(bot, "GateAndDispatch((Order Order", "GatePlan GateEvaluate(");
			Assert.That(flow.IndexOf("GateEvaluate(", StringComparison.Ordinal), Is.LessThan(flow.IndexOf("TryConsumeActions()", StringComparison.Ordinal)));
			Assert.That(flow.IndexOf("TryConsumeActions()", StringComparison.Ordinal), Is.LessThan(flow.IndexOf("GateCommitLeases", StringComparison.Ordinal)));
			Assert.That(flow.IndexOf("GateCommitLeases", StringComparison.Ordinal), Is.LessThan(flow.IndexOf("world.IssueOrder", StringComparison.Ordinal)));
			Assert.That(flow.IndexOf("world.IssueOrder", StringComparison.Ordinal), Is.LessThan(flow.IndexOf("GateRecord", StringComparison.Ordinal)));
		}

		sealed class RecordingLeases : IBotUnitLeases
		{
			public BotLease? Held;
			public readonly List<string> Calls = new();

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public void Release(Actor actor, string owner) => Calls.Add("legacyRelease(" + owner + ")");
			public bool IsClaimedByOther(Actor actor, string owner) => false;
			public BotLease? LeaseOf(Actor actor) => Held;
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks)
			{
				Calls.Add("legacyTransfer(" + newOwner + ")");
				return true;
			}

			public bool Release(Actor actor, string owner, long token)
			{
				Calls.Add("Release(" + owner + "," + token + ")");
				return true;
			}

			public long TransferLease(Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int durationTicks)
			{
				Calls.Add("TransferLease(" + expectedOwner + "," + expectedToken + "->" + newOwner + ")");
				return 11;
			}
		}
	}
}
