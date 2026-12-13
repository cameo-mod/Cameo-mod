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
	// UBA-CORE-02-STALE (row stale_order_guard). Step 1 (does a same-module, same-purpose mission replacement change the token?) is proved on the pure
	// table; step 2 (queued orders carry the token and revision, the gate refuses a mismatch, a renewal keeps them valid) and step 3 (the receipt is
	// recorded once even when afterDispatch throws) are driven world-free with plain int keys.
	[TestFixture]
	public sealed class BotStaleOrderTest
	{
		const string Mcv = "BaseBuilderBotModuleCA";
		const string Squad = "SquadManagerBotModuleCA";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static BotLeaseTable<int> Table() => new(true);

		// ---- step 1: what changes the token --------------------------------------------------------------------------------------------------------------

		[Test]
		public void Step1_ASameModuleSamePurposeMissionReplacementByTryClaimKeepsTheToken()
		{
			var t = Table();
			t.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, 10, 100, out var first);

			// "retarget the MCV": the module claims again for the same purpose. The table calls that a renewal.
			t.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, 20, 100, out var again);

			Assert.That(again, Is.EqualTo(first), "token 7 stays 7: a TryClaim cannot tell a renewal from a new mission");
			Assert.That(t.LeaseOf(1, 20).Value.Revision, Is.Zero);
		}

		[Test]
		public void Step1_TheTokenChangesOnlyForANewLeaseAPurposeChangeOrATransfer()
		{
			var t = Table();
			t.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, 10, 100, out var a);

			t.TryClaim(1, Mcv, BotLeasePurpose.Mission, 11, 100, out var purposeChanged);
			Assert.That(purposeChanged, Is.GreaterThan(a), "a changed purpose is a new lease");

			var transferred = t.Transfer(1, Mcv, purposeChanged, Mcv, BotLeasePurpose.Mission, 12, 100);
			Assert.That(transferred, Is.GreaterThan(purposeChanged), "a transfer, even to the same owner, is a new lease");

			Assert.That(t.Release(1, Mcv, transferred, 13), Is.True);
			t.TryClaim(1, Mcv, BotLeasePurpose.Mission, 14, 100, out var reclaimed);
			Assert.That(reclaimed, Is.GreaterThan(transferred), "release and claim: token 7 becomes 8");
		}

		// ---- the verbs: renew, renew exact, begin mission ---------------------------------------------------------------------------------------------------

		[Test]
		public void ARenewalKeepsTokenRevisionAndAcquiredTickAndMovesTheExpiry()
		{
			var t = Table();
			t.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, 10, 100, out var token);
			t.BeginMission(1, Mcv, token, 15, 100, out var rev);

			t.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, 50, 100, out var renewed);
			var l = t.LeaseOf(1, 50).Value;

			Assert.That(renewed, Is.EqualTo(token));
			Assert.That(l.Revision, Is.EqualTo(rev), "a plain renewal keeps the revision");
			Assert.That(l.AcquiredTick, Is.EqualTo(10));
			Assert.That(l.ExpiresTick, Is.EqualTo(150));
		}

		[Test]
		public void BeginMissionKeepsTheTokenRaisesTheRevisionAndRefusesAnythingButTheExactLease()
		{
			var t = Table();
			t.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, 10, 100, out var token);

			Assert.That(t.BeginMission(1, Mcv, token, 20, 100, out var r1), Is.True);
			Assert.That(r1, Is.EqualTo(1));
			Assert.That(t.BeginMission(1, Mcv, token, 21, 100, out var r2), Is.True);
			Assert.That(r2, Is.EqualTo(2));
			var l = t.LeaseOf(1, 21).Value;
			Assert.That((l.Token, l.Revision, l.AcquiredTick), Is.EqualTo((token, 2, 10)));

			Assert.That(t.BeginMission(1, Squad, token, 22, 100, out _), Is.False, "another owner");
			Assert.That(t.BeginMission(1, Mcv, token + 1, 22, 100, out _), Is.False, "another lease");
			Assert.That(t.BeginMission(1, Mcv, 0, 22, 100, out _), Is.False, "token 0 never matches");
			Assert.That(t.BeginMission(2, Mcv, token, 22, 100, out _), Is.False, "a free key is not created");
			Assert.That(t.BeginMission(1, Mcv, token, 500, 100, out _), Is.False, "an expired lease is not revived");
			Assert.That(t.LeaseOf(1, 21).Value.Revision, Is.EqualTo(2), "refusals changed nothing");
		}

		[Test]
		public void TryRenewExpectedRenewsOnlyTheLeaseTheCallerMeans()
		{
			var t = Table();
			t.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, 10, 100, out var token);

			Assert.That(t.TryRenewExpected(1, Mcv, token, BotLeasePurpose.McvExpansion, 40, 100), Is.True);
			var l = t.LeaseOf(1, 40).Value;
			Assert.That((l.Token, l.Revision, l.AcquiredTick, l.ExpiresTick), Is.EqualTo((token, 0, 10, 140)));

			Assert.That(t.TryRenewExpected(1, Mcv, token + 1, BotLeasePurpose.McvExpansion, 41, 100), Is.False, "another lease");
			Assert.That(t.TryRenewExpected(1, Mcv, 0, BotLeasePurpose.McvExpansion, 41, 100), Is.False, "token 0");
			Assert.That(t.TryRenewExpected(1, Mcv, token, BotLeasePurpose.Mission, 41, 100), Is.False, "another purpose is a new lease, not a renewal");
			Assert.That(t.TryRenewExpected(1, Squad, token, BotLeasePurpose.McvExpansion, 41, 100), Is.False, "another owner");
			Assert.That(t.TryRenewExpected(2, Mcv, token, BotLeasePurpose.McvExpansion, 41, 100), Is.False, "never creates a lease");
			Assert.That(t.TryRenewExpected(1, Mcv, token, BotLeasePurpose.McvExpansion, 500, 100), Is.False, "never revives an expired lease");
			Assert.That(t.LeaseOf(1, 41).Value.ExpiresTick, Is.EqualTo(140), "refusals changed nothing");
		}

		[Test]
		public void WithTheLifecycleOnAGoneOrCapturedUnitIsNeitherRenewedNorGivenANewMission()
		{
			// CORE-02 hooks: a liveness test and the owner-change stamp (Actor.Generation in the registry). The two new verbs must honour them like every other entry.
			var gone = new HashSet<int>();
			var generation = new Dictionary<int, long> { [1] = 5, [2] = 5 };
			var t = new BotLeaseTable<int>(true) { IsGone = gone.Contains, Stamp = k => generation[k] };
			t.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, 10, 100, out var tok1);
			t.TryClaim(2, Mcv, BotLeasePurpose.McvExpansion, 10, 100, out var tok2);

			gone.Add(1); // dead
			generation[2] += 2; // captured and returned: the engine bumps Generation on every owner change

			Assert.That(t.TryRenewExpected(1, Mcv, tok1, BotLeasePurpose.McvExpansion, 20, 100), Is.False);
			Assert.That(t.BeginMission(1, Mcv, tok1, 20, 100, out _), Is.False);
			Assert.That(t.TryRenewExpected(2, Mcv, tok2, BotLeasePurpose.McvExpansion, 20, 100), Is.False, "a unit that changed owner never gets its old lease back");
			Assert.That(t.BeginMission(2, Mcv, tok2, 20, 100, out _), Is.False);
		}

		[Test]
		public void TryRenewExpectedDoesNotAskWhetherTheUnitIsInTheWorld()
		{
			// Cargo in a transport is out of the world and alive: its lease is renewed. The registry uses RenewGone (dead or foreign), not the legacy IsGone.
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("bool RenewGone(Actor a) => a.IsDead || a.Owner != player;"));
			var renew = registry[registry.IndexOf("bool IBotUnitLeases.TryRenewExpected", StringComparison.Ordinal)..];
			renew = renew[..renew.IndexOf("bool IBotUnitLeases.BeginMission", StringComparison.Ordinal)];
			Assert.That(renew, Does.Contain("RenewGone(actor)").And.Not.Contain("IsInWorld").And.Not.Contain("IsGone("));
			var begin = registry[registry.IndexOf("bool IBotUnitLeases.BeginMission", StringComparison.Ordinal)..];
			begin = begin[..begin.IndexOf("Missions++;", StringComparison.Ordinal)];
			Assert.That(begin, Does.Contain("RenewGone(actor)"));
		}

		// ---- step 2: the stamp rules ----------------------------------------------------------------------------------------------------------------------

		static BotLease Lease(string owner, long token, int revision = 0) => new(owner, BotLeasePurpose.McvExpansion, 1, 1000, token, revision);

		[Test]
		public void AnOrderIsStampedOnlyWithALeaseTheIssuerTypeHolds()
		{
			Assert.That(BotOrderStale.Captures(Mcv, Lease(Mcv, 7)), Is.True);
			Assert.That(BotOrderStale.Captures(Mcv + "@2", Lease(Mcv, 7)), Is.True, "instances of one module are one subsystem");
			Assert.That(BotOrderStale.Captures(Mcv, Lease(Squad, 7)), Is.False, "another module holds it: the ordinary gate decides");
			Assert.That(BotOrderStale.Captures(Mcv, null), Is.False, "no lease: nothing to carry");
			Assert.That(BotOrderStale.Captures(null, Lease(Mcv, 7)), Is.False, "no issuer");
			Assert.That(BotOrderStale.Captures(Mcv, Lease(Mcv, 0)), Is.False, "an unversioned lease (token 0) carries nothing");
		}

		[Test]
		public void ARenewalKeepsAQueuedOrderValidButANewLeaseOrANewMissionKillsIt()
		{
			var stamp = BotOrderStale.Stamp(Lease(Mcv, 7));

			Assert.That(BotOrderStale.IsStale(Mcv, Lease(Mcv, 7), stamp), Is.False, "plain renewal: same token, same revision");
			Assert.That(BotOrderStale.IsStale(Mcv, Lease(Mcv, 8), stamp), Is.True, "the same module re-leased the unit: token 7 -> 8");
			Assert.That(BotOrderStale.IsStale(Mcv, Lease(Mcv, 7, 1), stamp), Is.True, "BeginMission: same token, revision 0 -> 1");
			Assert.That(BotOrderStale.IsStale(Mcv + "@2", Lease(Mcv, 8), stamp), Is.True, "a squad passed between instances of one module is a transfer");

			Assert.That(BotOrderStale.IsStale(Mcv, null, stamp), Is.False, "released or expired: the order still goes out (a module may release right after its last order)");
			Assert.That(BotOrderStale.IsStale(Mcv, Lease(Squad, 9), stamp), Is.False, "another module holds it: not judged here, the ordinary gate judges");
			Assert.That(BotOrderStale.IsStale(null, Lease(Mcv, 8), stamp), Is.False);
			Assert.That(BotOrderStale.IsStale(Mcv, Lease(Mcv, 8), default), Is.False, "no stamp, no judgement");
		}

		// ---- the whole path on the pure pieces: queue, lease moves, dispatch ------------------------------------------------------------------------------

		/// <summary>The gate as ModularBot wires it, world-free: capture at queue time, judge at dispatch, through BotOrderDispatch.Run.</summary>
		sealed class MiniGate
		{
			public readonly BotLeaseTable<int> Table = new(true);
			public int Dispatched;
			public int Recorded;
			public int Now = 100;

			public BotOrderStamps<int> Queue(string issuer, int unit)
			{
				var lease = Table.LeaseOf(unit, Now);
				if (!BotOrderStale.Captures(issuer, lease))
					return null;

				var stamps = new BotOrderStamps<int>();
				stamps.Add(unit, BotOrderStale.Stamp(lease.Value));
				return stamps;
			}

			public BotDispatchResult Dispatch(string issuer, int unit, BotOrderStamps<int> stamps, Action afterDispatch = null) =>
				BotOrderDispatch.Run(
					() => stamps != null && stamps.TryGet(unit, out var s) && BotOrderStale.IsStale(issuer, Table.LeaseOf(unit, Now), s) ? null : (object)unit,
					plan => plan == null,
					_ => true,
					() => true,
					_ => true,
					_ => Dispatched++,
					_ => afterDispatch?.Invoke(),
					_ => Recorded++);
		}

		[Test]
		public void QueuedOrderSurvivesARenewalAndDiesWhenTheSameModuleReLeasesTheUnit()
		{
			var g = new MiniGate();
			g.Table.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, g.Now, 500, out var token7);
			var stamps = g.Queue(Mcv, 1);

			g.Now += 30;
			g.Table.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, g.Now, 500, out _); // heartbeat
			Assert.That(g.Dispatch(Mcv, 1, stamps), Is.EqualTo(BotDispatchResult.Issued), "a plain renewal keeps the queued order valid");
			Assert.That((g.Dispatched, g.Recorded), Is.EqualTo((1, 1)));

			var stamps2 = g.Queue(Mcv, 1);
			g.Table.Release(1, Mcv, token7, g.Now);
			g.Table.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, g.Now, 500, out var token8);
			Assert.That(token8, Is.GreaterThan(token7));
			Assert.That(g.Dispatch(Mcv, 1, stamps2), Is.EqualTo(BotDispatchResult.Refused), "the new mission (token 7 -> 8) invalidates the old order");
			Assert.That((g.Dispatched, g.Recorded), Is.EqualTo((1, 2)), "refused: recorded once, never dispatched");
		}

		[Test]
		public void BeginMissionInvalidatesTheQueuedOrderEvenThoughTheTokenStays()
		{
			var g = new MiniGate();
			g.Table.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, g.Now, 500, out var token);
			var stamps = g.Queue(Mcv, 1);

			g.Now += 5;
			Assert.That(g.Table.BeginMission(1, Mcv, token, g.Now, 500, out _), Is.True);
			Assert.That(g.Table.LeaseOf(1, g.Now).Value.Token, Is.EqualTo(token));

			Assert.That(g.Dispatch(Mcv, 1, stamps), Is.EqualTo(BotDispatchResult.Refused));
			Assert.That(g.Dispatched, Is.Zero);
			Assert.That(g.Dispatch(Mcv, 1, g.Queue(Mcv, 1)), Is.EqualTo(BotDispatchResult.Issued), "an order queued under the new mission goes out");
		}

		[Test]
		public void AReleasedUnitStillGetsItsLastOrderAndAnUnstampedOrderIsNeverJudged()
		{
			var g = new MiniGate();
			g.Table.TryClaim(1, Mcv, BotLeasePurpose.McvExpansion, g.Now, 500, out var token);
			var stamps = g.Queue(Mcv, 1);
			g.Table.Release(1, Mcv, token, g.Now);

			Assert.That(g.Dispatch(Mcv, 1, stamps), Is.EqualTo(BotDispatchResult.Issued), "release-after-queue is the common legal pattern");
			Assert.That(g.Queue(Squad, 1), Is.Null, "a unit nobody holds carries no stamp");
			Assert.That(g.Dispatch(Squad, 1, null), Is.EqualTo(BotDispatchResult.Issued));
		}

		// ---- step 3: the receipt is recorded once ----------------------------------------------------------------------------------------------------

		[Test]
		public void P1_TheReceiptIsRecordedOnceWhenAfterDispatchThrowsAndTheOrderIsNeverSentAgain()
		{
			var g = new MiniGate();
			var ex = Assert.Throws<InvalidOperationException>(() => g.Dispatch(Mcv, 1, null, () => throw new InvalidOperationException("handler")));

			Assert.That(ex.Message, Is.EqualTo("handler"), "the exception is not swallowed");
			Assert.That(g.Dispatched, Is.EqualTo(1), "dispatched once");
			Assert.That(g.Recorded, Is.EqualTo(1), "recorded once, not lost and not doubled");
		}

		[Test]
		public void P1_TheNormalOrderOfStepsIsUnchanged()
		{
			var steps = new List<string>();
			var result = BotOrderDispatch.Run(
				() => { steps.Add("evaluate"); return 1; },
				_ => false,
				_ => true,
				() => { steps.Add("budget"); return true; },
				_ => { steps.Add("commit"); return true; },
				_ => steps.Add("dispatch"),
				_ => steps.Add("after"),
				_ => steps.Add("record"));

			Assert.That(result, Is.EqualTo(BotDispatchResult.Issued));
			Assert.That(steps, Is.EqualTo(new[] { "evaluate", "budget", "commit", "dispatch", "after", "record" }));
		}

		// ---- wiring and the switch -------------------------------------------------------------------------------------------------------------------

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndHasAnAblationId()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly bool StaleOrderGuard = false;"));
			Assert.That(registry, Does.Contain("Info.StaleOrderGuard && !ablateStale.Off(player, AblationIds.StaleOrderGuard)"));

			var field = typeof(AblationIds).GetField("StaleOrderGuard");
			Assert.That(field, Is.Not.Null);
			Assert.That(field.IsLiteral && field.IsPublic, Is.True);
			Assert.That(field.GetRawConstantValue(), Is.EqualTo("stale_order_guard"));

			var yaml = Source("packaging/ai.yaml");
			var block = yaml[yaml.IndexOf("\tBotUnitLeaseRegistry:", StringComparison.Ordinal)..];
			block = block[..block.IndexOf("RequiresCondition: genericbot", StringComparison.Ordinal)];
			Assert.That(block, Does.Contain("StaleOrderGuard: true"));
		}

		[Test]
		public void TheQueueEntryCarriesTheStampsAndTheGateJudgesThemInsideTheDispatchSteps()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");

			// the queue entry has a fifth member (EnqueuedTick) and both queue paths fill it
			Assert.That(bot, Does.Contain("LinkedList<(Order Order, string Issuer, bool Emergency, BotModules.BotOrderStamps<Actor> Stamps, int EnqueuedTick)> orders"));
			Assert.That(bot.Split("Stamps: CaptureStamps(by, order)").Length - 1, Is.EqualTo(2), "QueueOrder and QueueOrderTracked");

			// capture reads nothing when the row is off or there is no registry (classic)
			var capture = bot[bot.IndexOf("BotModules.BotOrderStamps<Actor> CaptureStamps(", StringComparison.Ordinal)..];
			capture = capture[..capture.IndexOf("public int StaleOrders", StringComparison.Ordinal)];
			Assert.That(capture, Does.Contain("BotUnitLeases.Of(player) is not BotModules.BotUnitLeaseRegistry registry || !registry.StaleOrderGuardOn"));
			Assert.That(capture, Does.Contain("return null;"));

			// the judgement is in the evaluate step that BotOrderDispatch.Run calls, before the ordinary verdict; the revalidation compares the revision too
			Assert.That(bot, Does.Contain("() => GateEvaluate(item.Issuer, item.Emergency, item.Order, item.Stamps),"));
			var evaluate = bot[bot.IndexOf("GatePlan GateEvaluate(", StringComparison.Ordinal)..];
			Assert.That(evaluate.IndexOf("BotOrderStale.IsStale(", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(evaluate.IndexOf("BotOrderGate<Actor>.Decide(", StringComparison.Ordinal)));
			Assert.That(bot, Does.Contain("(lease?.Revision ?? 0) != m.HolderRevision"));

			// the stale member is counted and logged, and skips the conflict counters
			var record = bot[bot.IndexOf("void GateRecord(GatePlan plan)", StringComparison.Ordinal)..];
			Assert.That(record.IndexOf("BotOrderVerdict.Stale", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(record.IndexOf("gate.Judge(", StringComparison.Ordinal)));
		}

		[Test]
		public void TheDefaultInterfaceMembersLeaveAnImplementerWithoutTokensUnchanged()
		{
			IBotUnitLeases plain = new NoTokens();
			Assert.That(plain.TryRenewExpected(null, "x", 5, BotLeasePurpose.Squad, 10), Is.True, "renews like TryClaim");
			Assert.That(plain.BeginMission(null, "x", 5, 10, out var revision), Is.True);
			Assert.That(revision, Is.Zero, "no revision concept: orders carry 0 and nothing is refused");
			Assert.That(BotUnitLeases.TryRenewExpected(null, null, "x", 5, BotLeasePurpose.Squad, 10), Is.True, "no service: nothing is held");
			Assert.That(BotUnitLeases.BeginMission(null, null, "x", 5, 10, out var none), Is.True);
			Assert.That(none, Is.Zero);
		}

		sealed class NoTokens : IBotUnitLeases
		{
			public bool TryClaim(OpenRA.Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public void Release(OpenRA.Actor actor, string owner) { }
			public bool IsClaimedByOther(OpenRA.Actor actor, string owner) => false;
			public BotLease? LeaseOf(OpenRA.Actor actor) => new BotLease("x", BotLeasePurpose.Squad, 0, 100);
			public bool Preempt(OpenRA.Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public bool Transfer(OpenRA.Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => true;
		}
	}
}
