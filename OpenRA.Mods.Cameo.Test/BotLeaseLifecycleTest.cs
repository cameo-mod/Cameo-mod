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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// UBA-CORE-02: the lease lifecycle beyond the token foundation: UA-12 capture, UA-14 unknown, UA-17 save/load, UA-18 alliance, UA-25 budget exhaustion,
	// the exact (migrated lane) operations, and reentrant / throwing end handlers. World-free: plain int keys, a "gone" set stands in for captured / dead actors.
	[TestFixture]
	public sealed class BotLeaseLifecycleTest
	{
		const string Squad = "SquadManagerBotModuleCA";
		const string Protection = "ProtectionBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static (BotLeaseTable<int> Table, HashSet<int> Gone, List<BotLeaseEnd<int>> Ends) Make(bool enforce = true, long startToken = 0)
		{
			var gone = new HashSet<int>();
			var ends = new List<BotLeaseEnd<int>>();
			var t = new BotLeaseTable<int>(enforce, startToken) { IsGone = gone.Contains };
			t.OnEnded += ends.Add;
			return (t, gone, ends);
		}

		// ---- UA-12: capture, mind control, death

		[Test]
		public void UA12_ACapturedKeyReadsAsNoLeaseWithoutAnyMutation()
		{
			var (t, gone, ends) = Make();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out _);
			gone.Add(1);

			Assert.That(t.LeaseOf(1, 11), Is.Null);
			Assert.That(t.IsClaimedByOther(1, Protection, 11), Is.False);
			Assert.That(t.ActiveLeases(11), Is.Empty);
			Assert.That(t.Admits(1, Protection, 99, 11), Is.True, "no live lease: nothing to be stale against");
			Assert.That(ends, Is.Empty, "reads never mutate or announce (the order gate evaluates purely)");
			Assert.That(t.Count, Is.EqualTo(1), "still stored until a mutating call or the sweep");
		}

		[Test]
		public void UA12_ARecapturedUnitNeverGetsItsOldLeaseOrTokenBack()
		{
			var (t, gone, ends) = Make();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var oldToken);
			gone.Add(1); // captured
			Assert.That(t.SweepGone(20), Is.EqualTo(1));
			gone.Remove(1); // freed again, back to the player

			Assert.That(t.LeaseOf(1, 30), Is.Null, "the old lease did not come back");
			Assert.That(ends.Single().Reason, Is.EqualTo(BotLeaseEndReason.Gone));
			Assert.That(ends.Single().Generation, Is.EqualTo(oldToken));

			t.TryClaim(1, Protection, BotLeasePurpose.Mission, 40, 0, out var fresh);
			Assert.That(fresh, Is.GreaterThan(oldToken));
			Assert.That(t.Release(1, Protection, oldToken, 41), Is.False, "the old token is dead");
		}

		[Test]
		public void UA12_AMutatingCallOnACapturedKeyDropsTheOldLeaseWithAGoneEventFirst()
		{
			var (t, gone, ends) = Make();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var oldToken);
			gone.Add(1); // captured: the old holder's lease is not live, so a claim by another module is not refused

			Assert.That(t.TryClaim(1, Protection, BotLeasePurpose.Mission, 20, 0, out var token), Is.True);
			Assert.That(token, Is.GreaterThan(oldToken));
			Assert.That(ends.Single().Reason, Is.EqualTo(BotLeaseEndReason.Gone));
		}

		[Test]
		public void UA12_PreemptTransferAndPruneAlsoReportGoneNotPreempted()
		{
			var (t, gone, ends) = Make();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out _);
			t.TryClaim(2, Squad, BotLeasePurpose.Squad, 10, 0, out _);
			t.TryClaim(3, Squad, BotLeasePurpose.Squad, 10, 0, out _);
			gone.UnionWith([1, 2, 3]);

			Assert.That(t.TryPreempt(1, Protection, BotLeasePurpose.Emergency, 20, 0, out var previous), Is.True);
			Assert.That(previous, Is.Null, "a gone unit had no live holder to tell");
			gone.Remove(1);
			t.Transfer(2, Protection, BotLeasePurpose.Mission, 20, 0);
			gone.Remove(2);
			t.Prune(21, _ => false);

			Assert.That(ends.Select(e => e.Reason), Is.All.EqualTo(BotLeaseEndReason.Gone));
			Assert.That(ends, Has.Count.EqualTo(3));
		}

		// ---- UA-14: unknown is a third answer

		[Test]
		public void UA14_InspectSeparatesFreeExpiredActiveAndUnknown()
		{
			var (t, gone, _) = Make();
			Assert.That(t.Inspect(1, 5, out _), Is.EqualTo(BotLeaseState.Free));
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 100, out _);
			Assert.That(t.Inspect(1, 20, out var l), Is.EqualTo(BotLeaseState.Active));
			Assert.That(l.Owner, Is.EqualTo(Squad));
			Assert.That(t.Inspect(1, 200, out _), Is.EqualTo(BotLeaseState.Expired));
			gone.Add(1);
			Assert.That(t.Inspect(1, 20, out _), Is.EqualTo(BotLeaseState.Unknown), "a gone actor is Unknown, never Free or Released");
			Assert.That(t.Inspect(7, 20, out _), Is.EqualTo(BotLeaseState.Free));
			gone.Add(7);
			Assert.That(t.Inspect(7, 20, out _), Is.EqualTo(BotLeaseState.Unknown));
		}

		[Test]
		public void UA14_ExactOperationsAnswerUnknownForAGoneKeyAndRefuseTheRest()
		{
			var (t, gone, _) = Make(false); // the switch is OFF: exact operations do not depend on it
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 100, out var token);

			Assert.That(t.AdmitsExact(1, Squad, token, 20), Is.EqualTo(BotLeaseOutcome.Done));
			Assert.That(t.AdmitsExact(1, Squad + "@3", token, 20), Is.EqualTo(BotLeaseOutcome.Done), "same module type, another instance");
			Assert.That(t.AdmitsExact(1, Squad, 0, 20), Is.EqualTo(BotLeaseOutcome.Refused), "token 0");
			Assert.That(t.AdmitsExact(1, Squad, token + 1, 20), Is.EqualTo(BotLeaseOutcome.Refused), "stale token");
			Assert.That(t.AdmitsExact(1, Protection, token, 20), Is.EqualTo(BotLeaseOutcome.Refused), "another module");
			Assert.That(t.AdmitsExact(1, Squad, token, 200), Is.EqualTo(BotLeaseOutcome.Refused), "expired");
			Assert.That(t.AdmitsExact(9, Squad, token, 20), Is.EqualTo(BotLeaseOutcome.Refused), "missing");
			gone.Add(1);
			Assert.That(t.AdmitsExact(1, Squad, token, 20), Is.EqualTo(BotLeaseOutcome.Unknown));
		}

		[Test]
		public void UA14_ExactReleaseNeedsTheRealTokenAndSaysUnknownForAGoneKey()
		{
			var (t, gone, ends) = Make(false);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var token);

			Assert.That(t.ReleaseExact(1, Squad, 0, 20), Is.EqualTo(BotLeaseOutcome.Refused), "token 0 fails from a migrated lane even with the switch off");
			Assert.That(t.ReleaseExact(1, Squad, token + 1, 20), Is.EqualTo(BotLeaseOutcome.Refused));
			Assert.That(t.ReleaseExact(1, Protection, token, 20), Is.EqualTo(BotLeaseOutcome.Refused));
			Assert.That(t.LeaseOf(1, 21), Is.Not.Null, "refusals change nothing");
			Assert.That(t.ReleaseExact(1, Squad, token, 20), Is.EqualTo(BotLeaseOutcome.Done));
			Assert.That(t.ReleaseExact(1, Squad, token, 21), Is.EqualTo(BotLeaseOutcome.Refused), "a duplicate release is a visible no-op");

			t.TryClaim(2, Squad, BotLeasePurpose.Squad, 30, 0, out var t2);
			gone.Add(2);
			Assert.That(t.ReleaseExact(2, Squad, t2, 31), Is.EqualTo(BotLeaseOutcome.Unknown), "the release was not done: the unit is gone");
			Assert.That(ends.Last().Reason, Is.EqualTo(BotLeaseEndReason.Gone));
			Assert.That(t.Count, Is.EqualTo(0));
		}

		[Test]
		public void UA14_CompareAndTransferNeedsTheExpectedOldOwnerAndToken()
		{
			var (t, gone, _) = Make(false);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var token);

			Assert.That(t.TransferExact(1, Squad, 0, Protection, BotLeasePurpose.Mission, 20, 0, out var n), Is.EqualTo(BotLeaseOutcome.Refused));
			Assert.That(n, Is.EqualTo(0));
			Assert.That(t.TransferExact(1, Squad, token + 1, Protection, BotLeasePurpose.Mission, 20, 0, out _), Is.EqualTo(BotLeaseOutcome.Refused));
			Assert.That(t.TransferExact(1, Protection, token, Protection, BotLeasePurpose.Mission, 20, 0, out _), Is.EqualTo(BotLeaseOutcome.Refused), "wrong expected owner");
			Assert.That(t.TransferExact(9, Squad, token, Protection, BotLeasePurpose.Mission, 20, 0, out _), Is.EqualTo(BotLeaseOutcome.Refused), "a free key is not created by a transfer");
			Assert.That(t.LeaseOf(1, 21)?.Owner, Is.EqualTo(Squad));

			Assert.That(t.TransferExact(1, Squad, token, Protection, BotLeasePurpose.Mission, 20, 0, out var fresh), Is.EqualTo(BotLeaseOutcome.Done));
			Assert.That(fresh, Is.GreaterThan(token));
			Assert.That(t.TransferExact(1, Squad, token, Protection, BotLeasePurpose.Mission, 21, 0, out _), Is.EqualTo(BotLeaseOutcome.Refused), "the old token is stale");

			gone.Add(1);
			Assert.That(t.TransferExact(1, Protection, fresh, Squad, BotLeasePurpose.Squad, 22, 0, out _), Is.EqualTo(BotLeaseOutcome.Unknown));
		}

		// ---- UA-17: save / load

		[Test]
		public void UA17_ALoadedRegistryNeverReissuesASavedToken()
		{
			var (a, _, _) = Make();
			a.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var t1);
			a.TryClaim(2, Squad, BotLeasePurpose.Squad, 10, 0, out var t2);
			a.Release(2, Squad, t2, 11);
			var last = a.LastToken;
			var snapshot = a.Snapshot(12);

			var (b, _, _) = Make();
			Assert.That(b.Restore(last, snapshot, 12), Is.EqualTo(1));
			Assert.That(b.LeaseOf(1, 13)?.Token, Is.EqualTo(t1), "a restored lease keeps its token");

			b.TryClaim(3, Protection, BotLeasePurpose.Mission, 14, 0, out var fresh);
			Assert.That(fresh, Is.GreaterThan(last), "a new lease after a load is above every saved token (t2 included)");
			b.TryClaim(2, Protection, BotLeasePurpose.Mission, 15, 0, out var again);
			Assert.That(again, Is.Not.EqualTo(t2));
		}

		[Test]
		public void UA17_ARestoreDropsWhatItCannotTrustAndKeepsTheCounterAbove()
		{
			var (t, gone, _) = Make();
			gone.Add(2);
			var saved = new List<(int, BotLease)>
			{
				(1, new BotLease(Squad, BotLeasePurpose.Squad, 5, int.MaxValue, 7)),   // good
				(2, new BotLease(Squad, BotLeasePurpose.Squad, 5, int.MaxValue, 8)),   // the actor is gone (captured / dead)
				(3, new BotLease(Squad, BotLeasePurpose.Squad, 5, 20, 9)),             // expired
				(4, new BotLease(Squad, BotLeasePurpose.Squad, 5, int.MaxValue, 0)),   // no token
				(5, new BotLease(Squad, BotLeasePurpose.Squad, 5, int.MaxValue, 500)), // token above the saved counter: corrupt
			};

			Assert.That(t.Restore(10, saved, 30), Is.EqualTo(1));
			Assert.That(t.LeaseOf(1, 31)?.Token, Is.EqualTo(7));
			Assert.That(t.LeaseOf(5, 31), Is.Null);
			Assert.That(t.LastToken, Is.EqualTo(500), "even a rejected corrupt token raises the counter: it is never issued");
			t.TryClaim(6, Squad, BotLeasePurpose.Squad, 31, 0, out var next);
			Assert.That(next, Is.EqualTo(501));
		}

		[Test]
		public void UA17_ARestoreNeverOverwritesALeaseAlreadyHeldAndNullDataRestoresNothing()
		{
			var (t, _, _) = Make();
			t.TryClaim(1, Protection, BotLeasePurpose.Mission, 5, 0, out var live);

			Assert.That(t.Restore(10, [(1, new BotLease(Squad, BotLeasePurpose.Squad, 1, int.MaxValue, 3))], 6), Is.EqualTo(0));
			Assert.That(t.LeaseOf(1, 7)?.Token, Is.EqualTo(live));
			Assert.That(t.Restore(0, null, 6), Is.EqualTo(0));
			Assert.That(t.Restore(-5, [], 6), Is.EqualTo(0));
		}

		[Test]
		public void UA17_TheSavedTextFormRoundTripsAndRefusesGarbage()
		{
			var lease = new BotLease(Squad + "@2", BotLeasePurpose.Emergency, 120, int.MaxValue, 123456789012L);
			Assert.That(BotLeaseCodec.TryDecode(BotLeaseCodec.Encode(lease), out var back), Is.True);
			Assert.That(back, Is.EqualTo(lease));

			foreach (var bad in new[] { null, "", "x", "a|1|2|3", "|1|2|3|4", "a|99|2|3|4", "a|1|2|3|0", "a|1|2|3|-4", "a|x|2|3|4", "a|1|2|3|4|5", "a|1|2|z|4" })
				Assert.That(BotLeaseCodec.TryDecode(bad, out _), Is.False, "[" + bad + "]");
		}

		[Test]
		public void UA17_TheRegistryIsSavedAndRestoredOnlyForALiveOwnedActor()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("IBotTick, IGameSaveTraitData"));
			var save = registry[registry.IndexOf("IssueTraitData(Actor self)", StringComparison.Ordinal)..];
			Assert.That(save, Does.Contain("table.LastToken"));
			Assert.That(save, Does.Contain("table.Snapshot("));
			Assert.That(save, Does.Contain("if (self.World.IsReplay)"));
			Assert.That(save, Does.Contain("table.Restore(lastToken, saved,"));
			Assert.That(save, Does.Contain("world.GetActorById(id) is Actor actor"));
		}

		// ---- UA-18: an alliance change moves no lease

		[Test]
		public void UA18_AnAllianceChangeEndsNoLeaseAndMovesNone()
		{
			// Leases are keyed by actor and held by a module name: no key contains a team or a stance. A backstab changes who is an enemy, not who holds a unit.
			var (t, _, ends) = Make();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var token);
			var before = t.LeaseOf(1, 11);

			// (the alliance change: nothing in the table API takes a team) -> the lease is untouched by a sweep and a prune
			Assert.That(t.SweepGone(12), Is.EqualTo(0));
			t.Prune(12, _ => false);

			Assert.That(t.LeaseOf(1, 13), Is.EqualTo(before));
			Assert.That(t.Admits(1, Squad, token, 13), Is.True);
			Assert.That(ends, Is.Empty);

			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			var gone = registry[registry.IndexOf("bool IsGone(Actor a)", StringComparison.Ordinal)..];
			gone = gone[..gone.IndexOf('\n', StringComparison.Ordinal)];
			Assert.That(gone, Does.Not.Contain("Stance").And.Not.Contain("IsAlliedWith").And.Not.Contain("Team"), "liveness depends on the owner player only, never on a stance");
		}

		// ---- UA-25: budget (token) exhaustion publishes no half change

		[Test]
		public void UA25_ExhaustionInsideAGroupChangesNothingAndAnnouncesNothing()
		{
			var (t, _, ends) = Make(startToken: long.MaxValue - 2);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var a);
			t.TryClaim(2, Squad, BotLeasePurpose.Squad, 10, 0, out var b);
			Assert.That(t.TokensRemaining, Is.EqualTo(0));

			Assert.That(t.TryPreemptAll([1, 2, 3], Protection, BotLeasePurpose.Emergency, 20, 0, out _, out var pending), Is.False);
			Assert.That(pending, Is.Empty);
			Assert.That(t.LeaseOf(1, 21)?.Token, Is.EqualTo(a));
			Assert.That(t.LeaseOf(2, 21)?.Token, Is.EqualTo(b));
			Assert.That(t.LeaseOf(3, 21), Is.Null);
			Assert.That(ends, Is.Empty);
		}

		[Test]
		public void UA25_ExhaustionRefusesTransfersAndExactTransfersWithoutAChange()
		{
			var (t, _, ends) = Make(startToken: long.MaxValue - 1);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var token);
			Assert.That(t.TokensExhausted, Is.True);

			Assert.That(t.Transfer(1, Protection, BotLeasePurpose.Mission, 20, 0), Is.EqualTo(0));
			Assert.That(t.TransferExact(1, Squad, token, Protection, BotLeasePurpose.Mission, 20, 0, out var n), Is.EqualTo(BotLeaseOutcome.Refused));
			Assert.That(n, Is.EqualTo(0));
			Assert.That(t.TryPreempt(1, Protection, BotLeasePurpose.Emergency, 20, 0, out _), Is.False);
			Assert.That(t.LeaseOf(1, 21)?.Owner, Is.EqualTo(Squad));
			Assert.That(ends, Is.Empty);

			// A renewal needs no new token and still works; a load never lowers the counter.
			Assert.That(t.TryClaim(1, Squad, BotLeasePurpose.Squad, 22, 0, out var renewed), Is.True);
			Assert.That(renewed, Is.EqualTo(token));
			var (b, _, _) = Make();
			b.Restore(long.MaxValue, [], 0);
			Assert.That(b.TokensExhausted, Is.True);
			Assert.That(b.TryClaim(1, Squad, BotLeasePurpose.Squad, 1, 0, out var none), Is.False);
			Assert.That(none, Is.EqualTo(0));
		}

		// ---- reentrant and throwing end handlers

		[Test]
		public void Handler_AReentrantReleaseClaimAndTransferSeeTheStoredSuccessor()
		{
			var (t, _, _) = Make();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var old);
			var seen = new List<string>();
			t.OnEnded += end =>
			{
				// the successor is already stored: another module's claim is refused, a release by the old token does nothing, the successor is what a read returns
				seen.Add("claim:" + t.TryClaim(1, Protection, BotLeasePurpose.Mission, 21, 0, out _));
				seen.Add("stale:" + t.Release(1, Squad, end.Generation, 21));
				seen.Add("purpose:" + t.LeaseOf(1, 21)?.Purpose);
			};

			Assert.That(t.TryClaim(1, Squad, BotLeasePurpose.Mission, 20, 0, out var next), Is.True, "same owner, new purpose: a new lease and an end of the old one");
			Assert.That(next, Is.GreaterThan(old));
			Assert.That(seen, Is.EqualTo(new[] { "claim:False", "stale:False", "purpose:" + BotLeasePurpose.Mission }));
			Assert.That(t.LeaseOf(1, 22)?.Token, Is.EqualTo(next), "the handler changed nothing");
		}

		[Test]
		public void Handler_AThrowingSubscriberDoesNotHideTheEndFromTheOthersOrBreakTheState()
		{
			var (t, _, ends) = Make();
			var later = new List<long>();
			t.OnEnded += _ => throw new InvalidOperationException("faulty observer");
			t.OnEnded += end => later.Add(end.Generation);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var old);

			var thrown = Assert.Throws<AggregateException>(() => t.Release(1, Squad, old, 11));
			Assert.That(thrown.InnerExceptions.Single().Message, Does.Contain("faulty observer"));
			Assert.That(later, Is.EqualTo(new[] { old }), "the subscriber after the faulty one was still served");
			Assert.That(ends.Single().Generation, Is.EqualTo(old), "the one recorded before it too");
			Assert.That(t.LeaseOf(1, 12), Is.Null, "the release itself is complete");
		}

		[Test]
		public void Handler_AThrowingSubscriberDoesNotHalfPublishAGroupOrSkipLaterEnds()
		{
			var (t, _, _) = Make();
			var delivered = new List<int>();
			t.OnEnded += end => { delivered.Add(end.Key); if (end.Key == 1) throw new InvalidOperationException("boom"); };
			foreach (var k in new[] { 1, 2, 3 })
				t.TryClaim(k, Squad, BotLeasePurpose.Squad, 10, 0, out _);

			Assert.That(t.TryPreemptAll([1, 2, 3], Protection, BotLeasePurpose.Emergency, 20, 0, out _, out var ends), Is.True);
			Assert.That(t.Count, Is.EqualTo(3), "all three are stored before anything is announced");
			Assert.That(delivered, Is.Empty);

			Assert.Throws<AggregateException>(() => t.Publish(ends));
			Assert.That(delivered, Is.EqualTo(new[] { 1, 2, 3 }), "every end was delivered although the first handler threw");
		}

		[Test]
		public void Handler_APruneAndASweepFinishEvenWhenAnObserverThrows()
		{
			var (t, gone, _) = Make();
			t.OnEnded += _ => throw new InvalidOperationException("boom");
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 50, out _);
			t.TryClaim(2, Squad, BotLeasePurpose.Squad, 10, 0, out _);
			t.TryClaim(3, Squad, BotLeasePurpose.Squad, 10, 0, out _);
			gone.Add(2);
			gone.Add(3);

			Assert.Throws<AggregateException>(() => t.SweepGone(20));
			Assert.That(t.Count, Is.EqualTo(1), "both gone leases were removed before the error surfaced");
			Assert.Throws<AggregateException>(() => t.Prune(100, _ => false));
			Assert.That(t.Count, Is.EqualTo(0));
		}

		[Test]
		public void Handler_TheRegistryPublishesAndTellsEveryHolderEvenIfPublishingThrows()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			var after = registry[registry.IndexOf("afterDispatch = () =>\n", StringComparison.Ordinal)..];
			after = after[..after.IndexOf("return true;", StringComparison.Ordinal)];
			Assert.That(after, Does.Contain("try { table.Publish(ends); }"));
			Assert.That(after, Does.Contain("try { TellPreempted(live[i], previous[i], owner, purpose); }"));
			Assert.That(after.IndexOf("table.Publish", StringComparison.Ordinal), Is.LessThan(after.IndexOf("throw new AggregateException", StringComparison.Ordinal)));
		}

		// ---- the migrated lane at the order gate

		[Test]
		public void Gate_AMigratedLaneIsRefusedWithoutALiveLeaseAndTheDefaultIsUnchanged()
		{
			// default (not strict): an unleased unit passes, as before
			Assert.That(BotOrderGate<int>.Decide(Squad, null, true, false, null), Is.EqualTo(BotOrderVerdict.Allow));
			// strict: no lease (missing, expired or gone all read as "no holder") is refused when enforcing, counted when watching
			Assert.That(BotOrderGate<int>.Decide(Squad, null, true, false, null, strict: true), Is.EqualTo(BotOrderVerdict.Refuse));
			Assert.That(BotOrderGate<int>.Decide(Squad, null, false, false, null, strict: true), Is.EqualTo(BotOrderVerdict.Conflict));
			// strict holder of its own lease, or another instance of the same module, is allowed as ever
			Assert.That(BotOrderGate<int>.Decide(Squad + "@2", Squad, true, false, null, strict: true), Is.EqualTo(BotOrderVerdict.Allow));
			// an order outside any module (null issuer) is never refused
			Assert.That(BotOrderGate<int>.Decide(null, null, true, false, null, strict: true), Is.EqualTo(BotOrderVerdict.Allow));
			// an emergency from a listed module may still take the unit
			Assert.That(BotOrderGate<int>.Decide(Squad, null, true, true, new[] { Squad }, strict: true), Is.EqualTo(BotOrderVerdict.Preempt));
			Assert.That(BotOrderGate<int>.Decide(Protection, null, true, true, new[] { Squad }, strict: true), Is.EqualTo(BotOrderVerdict.Refuse));
			// another module's lease: same as before with or without strict
			Assert.That(BotOrderGate<int>.Decide(Protection, Squad, true, false, null, strict: true), Is.EqualTo(BotOrderVerdict.Refuse));
		}

		[Test]
		public void Gate_JudgeCountsTheStrictRefusalAndNoModuleIsMigratedByDefault()
		{
			var gate = new BotOrderGate<int>();
			var (verdict, first) = gate.Judge(Squad, null, true, false, null, strict: true);
			Assert.That(verdict, Is.EqualTo(BotOrderVerdict.Refuse));
			Assert.That(first, Is.True);
			Assert.That(gate.Refused, Is.EqualTo(1));

			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly HashSet<string> MigratedModules = [];"));
			Assert.That(registry, Does.Contain("Info.MigratedModules.Count > 0"), "an empty set is a cheap no");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Not.Contain("MigratedModules"), "no module is migrated yet (UBA-LEASE-MIGRATE has no owner)");
		}

		[Test]
		public void Gate_TheOrderGateAsksTheRegistryAndStaysPure()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");
			var eval = bot[bot.IndexOf("GatePlan GateEvaluate(", StringComparison.Ordinal)..];
			eval = eval[..eval.IndexOf("GateHoldersUnchanged", StringComparison.Ordinal)];
			Assert.That(eval, Does.Contain("registry.IsMigratedLane(issuer)"));
			Assert.That(eval, Does.Not.Contain("TryClaim").And.Not.Contain("Release(").And.Not.Contain("SweepGone").And.Not.Contain("Preempt"), "the evaluate step mutates nothing");
			Assert.That(bot, Does.Contain("registry.IsMigratedLane(plan.Issuer)"), "the record step judges the same way");
		}

		// ---- UA-14 on the lost-notice path and the registry sweep

		[Test]
		public void UA14_AnUnheardLeaseLostNoticeIsCountedAndTheRegistrySweepsEveryVisit()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("if (!HolderListens(previous))\n\t\t\t\tLeaseLostUnheard++;"));
			var tick = registry[registry.IndexOf("void IBotTick.BotTick(IBot bot)", StringComparison.Ordinal)..];
			Assert.That(tick.IndexOf("table.SweepGone(", StringComparison.Ordinal), Is.GreaterThan(0));
			Assert.That(tick.IndexOf("table.SweepGone(", StringComparison.Ordinal), Is.LessThan(tick.IndexOf("prune.TryFire(", StringComparison.Ordinal)), "the sweep runs on every visit, before the prune period gate");
			Assert.That(registry, Does.Contain("table = new BotLeaseTable<Actor> { IsGone = IsGone };"));
		}
	}
}
