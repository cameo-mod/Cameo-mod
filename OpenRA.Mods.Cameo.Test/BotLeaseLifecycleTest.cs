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
			a.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 5000, out var t1);
			a.TryClaim(2, Squad, BotLeasePurpose.Squad, 10, 5000, out var t2);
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
				(1, new BotLease(Squad, BotLeasePurpose.Squad, 5, 9000, 7)),            // good
				(2, new BotLease(Squad, BotLeasePurpose.Squad, 5, 9000, 8)),            // the actor is gone (captured / dead)
				(3, new BotLease(Squad, BotLeasePurpose.Squad, 5, 20, 9)),             // expired
				(4, new BotLease(Squad, BotLeasePurpose.Squad, 5, 9000, 0)),            // no token
				(5, new BotLease(Squad, BotLeasePurpose.Squad, 5, 9000, 500)),          // token above the saved counter: corrupt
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

			Assert.That(t.Restore(10, [(1, new BotLease(Squad, BotLeasePurpose.Squad, 1, 9000, 3))], 6), Is.EqualTo(0));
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
			Assert.That(save, Does.Contain("BotLeaseSave.Encode(table.LastToken"));
			Assert.That(save, Does.Contain("table.Snapshot("));
			Assert.That(save, Does.Contain("if (self.World.IsReplay || !LifecycleOn)"));
			Assert.That(save, Does.Contain("table.Restore(decoded.LastToken, saved,"));
			Assert.That(save, Does.Contain("decoded.Trusted"));
			Assert.That(save, Does.Contain("BotLeaseSave.Restorable(Info.RestoredPurposes, lease) && world.GetActorById(id) is Actor actor"));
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
			var gone = registry[registry.IndexOf("bool LifecycleGone(Actor a)", StringComparison.Ordinal)..];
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
		public void Handler_AnnounceRunsEveryStepEvenIfPublishingOrATellThrows()
		{
			var ran = new List<string>();
			var thrown = Assert.Throws<AggregateException>(() => BotLeaseAnnounce.Run(
				() => { ran.Add("publish"); throw new InvalidOperationException("publish"); },
				3,
				i => { ran.Add("tell" + i); if (i == 1) throw new InvalidOperationException("tell1"); }));

			Assert.That(ran, Is.EqualTo(new[] { "publish", "tell0", "tell1", "tell2" }));
			Assert.That(thrown.InnerExceptions.Select(e => e.Message), Is.EqualTo(new[] { "publish", "tell1" }));
			ran.Clear();
			Assert.DoesNotThrow(() => BotLeaseAnnounce.Run(() => ran.Add("publish"), 2, i => ran.Add("tell" + i)));
			Assert.That(ran, Is.EqualTo(new[] { "publish", "tell0", "tell1" }));

			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("afterDispatch = () => BotLeaseAnnounce.Run(() => table.Publish(ends), live.Count,"), "the registry hands its announce step to the tested helper");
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
			Assert.That(registry, Does.Contain("migrated.Count > 0"), "an empty set is a cheap no");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("MigratedModules:").Length - 1, Is.EqualTo(1), "one list, in the generic registry block");
			var strictLanes = System.Text.RegularExpressions.Regex.Match(yaml, @"\n\t\tMigratedModules: ([^\n]*)\n");
			Assert.That(strictLanes.Success, Is.True, "the registry has a MigratedModules line");
			var laneIds = strictLanes.Groups[1].Value.Split(',', System.StringSplitOptions.TrimEntries);
			Assert.That(laneIds, Does.Contain("HarvesterBotModuleCA"), "the harvester lane is strict (CONSOLIDATE-FINISH L1)");
			Assert.That(laneIds, Does.Contain("EngineerBotModule"), "the Engineer lane is strict (UBA-SPEC-01 L3-E)");
			Assert.That(laneIds, Does.Contain("ScoutBotModule"), "the Scout lane is strict (CONSOLIDATE-FINISH L2-S)");
			Assert.That(laneIds, Does.Contain("CratePickupBotModule"), "the Crate lane is strict (CONSOLIDATE-FINISH L2-C, M2-b)");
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
		public void UA14_AnUnheardLeaseLostNoticeIsCountedAndTheRegistrySweepsOnItsInterval()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("if (!HolderListens(previous))\n\t\t\t\tLeaseLostUnheard++;"));
			var tick = registry[registry.IndexOf("void IBotTick.BotTick(IBot bot)", StringComparison.Ordinal)..];
			Assert.That(tick.IndexOf("table.SweepGone(", StringComparison.Ordinal), Is.GreaterThan(0));
			Assert.That(tick.IndexOf("table.SweepGone(", StringComparison.Ordinal), Is.LessThan(tick.IndexOf("prune.TryFire(", StringComparison.Ordinal)), "the sweep runs on its interval, before the prune period gate");
			Assert.That(registry, Does.Contain("table.IsGone = LifecycleGone;"));
			Assert.That(registry, Does.Contain("int nextGoneSweepTick;"));
			Assert.That(registry, Does.Contain("if (LifecycleOn && world.WorldTick >= nextGoneSweepTick)"), "the sweep is gated by its interval");
		}

		// ---- fix round 1 (Fable HOLD 4223c643): B2 owner-change stamp, F2 restorable purposes, F3 untrusted counter, F4 save codec, row OFF arm

		static (BotLeaseTable<int> Table, Dictionary<int, long> Generation, List<BotLeaseEnd<int>> Ends) MakeStamped()
		{
			// Stands in for Actor.Generation: the engine bumps it on every owner change (ChangeOwnerSync), so capture and return = +2.
			var generation = new Dictionary<int, long> { [1] = 0, [2] = 0, [3] = 0, [4] = 0 };
			var ends = new List<BotLeaseEnd<int>>();
			var t = new BotLeaseTable<int>(true, 0) { Stamp = k => generation[k] };
			t.OnEnded += ends.Add;
			return (t, generation, ends);
		}

		[Test]
		public void B2_ACaptureAndReturnBetweenTwoVisitsKillsTheOldLeaseAndToken()
		{
			var (t, generation, ends) = MakeStamped();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var oldToken);
			generation[1] += 2; // captured and freed again: the unit looks live and ours, only the generation differs

			Assert.That(t.LeaseOf(1, 11), Is.Null, "the old lease is hidden even though the unit is ours again");
			Assert.That(t.IsClaimedByOther(1, Protection, 11), Is.False);
			Assert.That(t.SweepGone(12), Is.EqualTo(1));
			Assert.That(ends.Single().Reason, Is.EqualTo(BotLeaseEndReason.Gone));
			Assert.That(ends.Single().Generation, Is.EqualTo(oldToken));

			t.TryClaim(1, Protection, BotLeasePurpose.Mission, 13, 0, out var fresh);
			Assert.That(fresh, Is.GreaterThan(oldToken));
			Assert.That(t.Release(1, Squad, oldToken, 14), Is.False, "the old token is dead");
		}

		[Test]
		public void B2_EveryMutatingEntryJudgesTheOldLeaseGoneBeforeRestamping()
		{
			var (t, generation, ends) = MakeStamped();
			foreach (var k in new[] { 1, 2, 3, 4 })
				t.TryClaim(k, Squad, BotLeasePurpose.Squad, 10, 0, out _);

			foreach (var k in new[] { 1, 2, 3, 4 })
				generation[k] += 2;

			Assert.That(t.TryPreempt(1, Protection, BotLeasePurpose.Emergency, 20, 0, out var previous), Is.True);
			Assert.That(previous, Is.Null, "a captured unit had no live holder to tell");
			t.Transfer(2, Protection, BotLeasePurpose.Mission, 20, 0);
			Assert.That(t.TryClaim(3, Protection, BotLeasePurpose.Mission, 20, 0, out _), Is.True, "not refused by the dead lease of another module");
			t.Prune(21, _ => false);

			Assert.That(ends, Has.Count.EqualTo(4));
			Assert.That(ends.Select(e => e.Reason), Is.All.EqualTo(BotLeaseEndReason.Gone), "judged against the OLD stamp, not as Preempted / Transferred / Released");
		}

		[Test]
		public void B2_AFreshClaimIsStampedAgainAndStaysLiveUntilTheNextOwnerChange()
		{
			var (t, generation, _) = MakeStamped();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out _);
			generation[1] += 2;
			t.TryClaim(1, Protection, BotLeasePurpose.Mission, 20, 0, out var fresh);

			Assert.That(t.LeaseOf(1, 21)?.Token, Is.EqualTo(fresh), "the new lease carries the new generation");
			Assert.That(t.SweepGone(22), Is.EqualTo(0));
			generation[1]++;
			Assert.That(t.LeaseOf(1, 23), Is.Null, "the next owner change kills it too");
		}

		[Test]
		public void B2_ATableWithNoHookAndNoStampNeverSweepsAndNeverHidesALease()
		{
			var t = new BotLeaseTable<int>(true, 0);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var token);

			Assert.That(t.SweepGone(20), Is.EqualTo(0));
			Assert.That(t.LeaseOf(1, 21)?.Token, Is.EqualTo(token), "the row-off table behaves as before");
		}

		[Test]
		public void F2_ALeaseWithNoExpiryIsNeverBroughtBackByALoad()
		{
			var (t, _, _) = Make();
			var saved = new List<(int, BotLease)>
			{
				(1, new BotLease(Squad, BotLeasePurpose.Squad, 5, int.MaxValue, 7)), // a claim with no heartbeat failsafe
				(2, new BotLease(Squad, BotLeasePurpose.Squad, 5, 9000, 8)),
			};

			Assert.That(t.Restore(10, saved, 30), Is.EqualTo(1));
			Assert.That(t.LeaseOf(1, 31), Is.Null);
			Assert.That(t.LeaseOf(2, 31)?.Token, Is.EqualTo(8));
			Assert.That(t.LastToken, Is.EqualTo(10), "the dropped token is still below the counter, so it is never issued again");
		}

		[Test]
		public void F2_OnlyAPurposeWhoseModuleSavesItsOwnStateIsRestorable()
		{
			string[] mcv = ["McvExpansion"];
			Assert.That(BotLeaseSave.Restorable(mcv, new BotLease(Squad, BotLeasePurpose.McvExpansion, 1, 2, 3)), Is.True);
			Assert.That(BotLeaseSave.Restorable(mcv, new BotLease(Squad, BotLeasePurpose.Squad, 1, 2, 3)), Is.False);
			Assert.That(BotLeaseSave.Restorable([], new BotLease(Squad, BotLeasePurpose.McvExpansion, 1, 2, 3)), Is.False, "an empty set restores nothing");
			Assert.That(BotLeaseSave.Restorable(null, new BotLease(Squad, BotLeasePurpose.McvExpansion, 1, 2, 3)), Is.False);

			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly HashSet<string> RestoredPurposes = [\"McvExpansion\"];"));
		}

		[Test]
		public void F3_AnUnreadableCounterRestoresNothingAndJumpsTheCounterFarAboveEverythingSeen()
		{
			var (t, _, _) = Make();
			var saved = new List<(int, BotLease)> { (1, new BotLease(Squad, BotLeasePurpose.Squad, 5, 9000, 7)) };

			Assert.That(t.Restore(0, saved, 30, counterTrusted: false), Is.EqualTo(0));
			Assert.That(t.LeaseOf(1, 31), Is.Null);
			Assert.That(t.LastToken, Is.EqualTo(7 + BotLeaseTable<int>.RestoreUntrustedGap));
			t.TryClaim(2, Squad, BotLeasePurpose.Squad, 31, 0, out var next);
			Assert.That(next, Is.GreaterThan(7 + BotLeaseTable<int>.RestoreUntrustedGap), "a token of a lease that ended before the save can never be reissued");
		}

		[Test]
		public void F4_TheSaveFormRoundTripsInActorOrderAndIsTrusted()
		{
			var a = new BotLease(Squad, BotLeasePurpose.McvExpansion, 10, 900, 41);
			var b = new BotLease(Protection, BotLeasePurpose.Squad, 11, 950, 42);
			var nodes = BotLeaseSave.Encode(42, [(5u, a), (2u, b)]);

			Assert.That(nodes.Select(n => n.Key), Is.EqualTo(new[] { "LastToken", "Lease@2", "Lease@5" }));
			var decoded = BotLeaseSave.Decode(nodes);
			Assert.That(decoded.Trusted, Is.True);
			Assert.That(decoded.LastToken, Is.EqualTo(42));
			Assert.That(decoded.Leases, Is.EqualTo(new[] { (2u, b), (5u, a) }));
		}

		[Test]
		public void F4_ACounterThatIsMissingUnreadableNegativeOrBelowALeaseIsUntrusted()
		{
			var lease = BotLeaseCodec.Encode(new BotLease(Squad, BotLeasePurpose.Squad, 1, 900, 50));

			Assert.That(BotLeaseSave.Decode([("Lease@1", lease)]).Trusted, Is.False, "no counter node");
			Assert.That(BotLeaseSave.Decode([("LastToken", "x"), ("Lease@1", lease)]).Trusted, Is.False, "unreadable");
			Assert.That(BotLeaseSave.Decode([("LastToken", "-3"), ("Lease@1", lease)]).Trusted, Is.False, "negative");
			Assert.That(BotLeaseSave.Decode([("LastToken", "49"), ("Lease@1", lease)]).Trusted, Is.False, "a lease token above the counter");
			Assert.That(BotLeaseSave.Decode([("LastToken", "50"), ("Lease@1", lease)]).Trusted, Is.True);
			Assert.That(BotLeaseSave.Decode(null).Trusted, Is.False);
			Assert.That(BotLeaseSave.Decode(null).Leases, Is.Empty);
		}

		[Test]
		public void F4_UnreadableLeaseNodesAreSkippedAndTheFirstOfADuplicateActorWins()
		{
			var first = BotLeaseCodec.Encode(new BotLease(Squad, BotLeasePurpose.Squad, 1, 900, 5));
			var second = BotLeaseCodec.Encode(new BotLease(Protection, BotLeasePurpose.Squad, 1, 900, 6));
			var decoded = BotLeaseSave.Decode([("LastToken", "9"), ("Lease@7", first), ("Lease@7", second), ("Lease@8", "garbage"), ("Lease@x", first), ("Other", first)]);

			Assert.That(decoded.Leases, Has.Count.EqualTo(1));
			Assert.That(decoded.Leases[0].Lease.Owner, Is.EqualTo(Squad));
			Assert.That(decoded.Trusted, Is.True, "skipped nodes do not make the counter untrusted");
		}

		[Test]
		public void IsMigrated_NamesAnInstanceOrAModuleTypeAndAnEmptySetIsACheapNo()
		{
			Assert.That(BotUnitLeaseRegistry.IsMigrated(new HashSet<string>(), Squad), Is.False);
			Assert.That(BotUnitLeaseRegistry.IsMigrated(null, Squad), Is.False);
			Assert.That(BotUnitLeaseRegistry.IsMigrated(new HashSet<string> { Squad }, null), Is.False);
			Assert.That(BotUnitLeaseRegistry.IsMigrated(new HashSet<string> { Squad }, Squad), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsMigrated(new HashSet<string> { Squad }, Squad + "@2"), Is.True, "another instance of the module type");
			Assert.That(BotUnitLeaseRegistry.IsMigrated(new HashSet<string> { Squad + "@2" }, Squad + "@2"), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsMigrated(new HashSet<string> { Squad }, Protection), Is.False);
		}

		[Test]
		public void F1_TheGuardPointsUseTheLifecycleMeaningWhenTheRowIsOnAndTheLegacyOneWhenOff()
		{
			// off: dead, foreign and out-of-world all refuse (the old behaviour, unchanged)
			Assert.That(BotUnitLeaseRegistry.IsGoneFor(false, true, true, false), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsGoneFor(false, false, true, true), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsGoneFor(false, false, false, false), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsGoneFor(false, false, true, false), Is.False);

			// on: a unit in a transport or garrison (not in the world) is still claimable, preemptable and transferable (UA-11); dead and foreign still refuse
			Assert.That(BotUnitLeaseRegistry.IsGoneFor(true, false, false, false), Is.False);
			Assert.That(BotUnitLeaseRegistry.IsGoneFor(true, true, false, false), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsGoneFor(true, false, true, true), Is.True);
			Assert.That(BotUnitLeaseRegistry.IsGoneFor(true, false, true, false), Is.False);

			// every mutating entry asks the one guard, so none of them keeps a private legacy test (the five points of Fable F1)
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry.Split("!a.IsInWorld").Length - 1, Is.Zero, "no hand-written out-of-world test outside IsGoneFor");
			Assert.That(registry.Split("IsGone(actor)").Length - 1, Is.EqualTo(5), "claim, transfer x2 (plain + exact), preempt, legacy transfer");
			Assert.That(registry, Does.Contain("!IsGone(u)"), "the group commit");
		}

		[Test]
		public void B1_TheLifecycleRowIsOffInCodeUnarmedInYamlAndTheOffArmIsTheOldBehaviour()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly bool LeaseLifecycle = false;"));

			// the id exists as a public const of the partial AblationIds, which is how the DEV ablation registry finds it
			var field = typeof(AblationIds).GetField("LeaseLifecycle");
			Assert.That(field, Is.Not.Null);
			Assert.That(field.IsLiteral && field.IsPublic, Is.True);
			Assert.That(field.GetRawConstantValue(), Is.EqualTo("lease_lifecycle"));

			// the liveness hook and the stamp are installed in exactly one place, inside the row check; the constructor installs none
			Assert.That(registry.Split("table.IsGone =").Length - 1, Is.EqualTo(1));
			Assert.That(registry.Split("table.Stamp =").Length - 1, Is.EqualTo(1));
			var on = registry[registry.IndexOf("if (lifecycleOn)", StringComparison.Ordinal)..];
			Assert.That(on.IndexOf("table.IsGone = LifecycleGone;", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(on.IndexOf("return lifecycleOn;", StringComparison.Ordinal)));
			var ctor = registry[registry.IndexOf("public BotUnitLeaseRegistry(Actor self", StringComparison.Ordinal)..];
			ctor = ctor[..ctor.IndexOf("/// The guard every mutating entry", StringComparison.Ordinal)];
			Assert.That(ctor, Does.Not.Contain("IsGone").And.Not.Contain("Stamp"));

			// off: no save data, no restore, no per-visit sweep; the prune keeps the legacy meaning (dead, out of world, not ours)
			Assert.That(registry, Does.Contain("if (IsTraitDisabled || !LifecycleOn)\n\t\t\t\treturn null;"));
			Assert.That(registry, Does.Contain("if (self.World.IsReplay || !LifecycleOn)\n\t\t\t\treturn;"));
			Assert.That(registry, Does.Contain("if (LifecycleOn && world.WorldTick >= nextGoneSweepTick)\n\t\t\t{\n\t\t\t\tGone += table.SweepGone(world.WorldTick);\n\t\t\t\tnextGoneSweepTick = world.WorldTick + LeaseSweepIntervalTicks;\n\t\t\t}"));
			Assert.That(registry, Does.Contain("const int LeaseSweepIntervalTicks = 5;"));
			Assert.That(registry, Does.Contain("table.Prune(world.WorldTick, LifecycleOn ? LifecycleGone : IsGone)"));
			Assert.That(registry, Does.Contain("bool IsGone(Actor a) => IsGoneFor(LifecycleOn, a.IsDead, a.IsInWorld, a.Owner != player);"));
			Assert.That(registry, Does.Contain("bool LifecycleGone(Actor a) => a.IsDead || a.Owner != player;"), "UA-11: a unit in a transport or garrison is not gone");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("		LeaseLifecycle: true"), "armed in the generic yaml (USER 12-09: finish the single-owner rollout); off in code");
		}
	}
}
