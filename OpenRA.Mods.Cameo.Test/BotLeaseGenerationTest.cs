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
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// UBA-CORE-01 (UBA_IMPL_PLAN_01 Phase 1, switch LeaseGenerationTokens). Tests UA-01..07 and UA-26 of the actor-authority
	// checklist, driven on the pure lease table with plain int keys.
	[TestFixture]
	public sealed class BotLeaseGenerationTest
	{
		const string Squad = "SquadManagerBotModuleCA";
		const string Protection = "ProtectionBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static BotLeaseTable<int> Table(bool enforce = true) => new(enforce);

		[Test]
		public void UA01_TwoModulesRequestOneUnitAndOneLeaseWins()
		{
			var t = Table();
			Assert.That(t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var first), Is.True);
			Assert.That(t.TryClaim(1, Protection, BotLeasePurpose.Mission, 10, 0, out var second), Is.False);
			Assert.That(first, Is.GreaterThan(0));
			Assert.That(second, Is.EqualTo(0), "a refused claim has no generation");
			Assert.That(t.Count, Is.EqualTo(1));
			Assert.That(t.LeaseOf(1, 10)?.Owner, Is.EqualTo(Squad));
		}

		[Test]
		public void UA02_OldOwnersDelayedOrderIsRejectedBeforeSendAfterHandoff()
		{
			var t = Table();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var old);
			var current = t.Transfer(1, Protection, BotLeasePurpose.Mission, 20, 0);

			Assert.That(current, Is.GreaterThan(old), "a transfer returns the new generation");
			Assert.That(t.Admits(1, Squad, old, 21), Is.False, "the old owner's delayed order is refused");
			Assert.That(t.Admits(1, Protection, current, 21), Is.True);
			Assert.That(t.Admits(1, Protection, old, 21), Is.False, "the right owner with the old token is refused too");
			Assert.That(t.LeaseOf(1, 21)?.Generation, Is.EqualTo(current), "admission only reads");
		}

		[Test]
		public void UA03_OldOwnersLateReleaseKeepsTheCurrentLease()
		{
			var t = Table();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var old);
			var current = t.Transfer(1, Protection, BotLeasePurpose.Mission, 20, 0);

			Assert.That(t.Release(1, Squad, old, 30), Is.False, "not the owner any more");
			Assert.That(t.LeaseOf(1, 30)?.Owner, Is.EqualTo(Protection));

			// The same owner type handed the unit to itself (squad to squad): the token, not the name, tells the leases apart.
			var again = t.Transfer(1, Protection, BotLeasePurpose.Mission, 40, 0);
			Assert.That(again, Is.GreaterThan(current));
			Assert.That(t.Release(1, Protection, current, 50), Is.False, "a stale generation of the same owner cannot drop the newer lease");
			Assert.That(t.LeaseOf(1, 50)?.Generation, Is.EqualTo(again));
			Assert.That(t.Release(1, Protection, again, 60), Is.True);
			Assert.That(t.LeaseOf(1, 60), Is.Null);
		}

		[Test]
		public void UA04_SameOwnerNewMissionGetsANewGenerationAndTheOldTokenIsInvalid()
		{
			var t = Table();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 100, out var g1);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 20, 100, out var renewed);
			Assert.That(renewed, Is.EqualTo(g1), "the same owner and purpose renews: same token");

			t.TryClaim(1, Squad, BotLeasePurpose.Mission, 30, 100, out var g2);
			Assert.That(g2, Is.Not.EqualTo(g1));
			Assert.That(t.Admits(1, Squad, g1, 31), Is.False);
			Assert.That(t.Release(1, Squad, g1, 31), Is.False);
			Assert.That(t.Admits(1, Squad, g2, 31), Is.True);

			// After a release and a re-claim a number is never reused.
			t.Release(1, Squad, g2, 40);
			t.TryClaim(1, Squad, BotLeasePurpose.Mission, 50, 100, out var g3);
			Assert.That(g3, Is.GreaterThan(g2));
			Assert.That(t.Admits(1, Squad, g2, 51), Is.False);
		}

		[Test]
		public void UA05_MixedOwnerGroupChecksEveryMemberAndSendsNoUnauthorizedOne()
		{
			var t = Table();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var a1);
			t.TryClaim(2, Protection, BotLeasePurpose.Mission, 10, 0, out _);
			// 3 is free
			t.TryClaim(4, Squad, BotLeasePurpose.Squad, 10, 0, out var a4);
			t.Transfer(4, Protection, BotLeasePurpose.Mission, 15, 0); // the squad's token for 4 is stale now

			var group = new Dictionary<int, long> { [1] = a1, [2] = a1, [3] = 0, [4] = a4 };
			var sent = group.Where(m => t.Admits(m.Key, Squad, m.Value, 20)).Select(m => m.Key).OrderBy(k => k).ToArray();

			Assert.That(sent, Is.EqualTo(new[] { 1, 3 }), "1 is ours and current, 3 is free; 2 is another module's, 4's token is stale");
			Assert.That(t.LeaseOf(2, 20)?.Owner, Is.EqualTo(Protection));
			Assert.That(t.LeaseOf(4, 20)?.Owner, Is.EqualTo(Protection), "no member's lease was touched by the check");
		}

		[Test]
		public void UA06_LegitimateSameOwnerQueuedSequenceIsPreserved()
		{
			var t = Table();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 50, out var g);
			var admitted = 0;
			for (var tick = 11; tick <= 14; tick++)
			{
				if (t.Admits(1, Squad, g, tick))
					admitted++;
				t.TryClaim(1, Squad, BotLeasePurpose.Squad, tick, 50, out var renewed); // the heartbeat between queued orders
				Assert.That(renewed, Is.EqualTo(g));
			}

			Assert.That(admitted, Is.EqualTo(4), "every order of the owner's own sequence is admitted");
		}

		[Test]
		public void UA07_AlreadyTransmittedOrderIsNotRolledBackByARejection()
		{
			var ended = new List<BotLeaseEnd<int>>();
			var t = Table();
			t.OnEnded += ended.Add;
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var old);
			t.Transfer(1, Protection, BotLeasePurpose.Mission, 20, 0);
			var before = ended.Count;

			// The old owner's order was already sent: the table has nothing to roll back. A late admission or release attempt is a
			// pure refusal: no lease changes and no terminal event is invented.
			Assert.That(t.Admits(1, Squad, old, 21), Is.False);
			Assert.That(t.Release(1, Squad, old, 21), Is.False);
			Assert.That(ended.Count, Is.EqualTo(before));
			Assert.That(t.LeaseOf(1, 21)?.Owner, Is.EqualTo(Protection));
		}

		[Test]
		public void UA26_DuplicateTerminalEventGivesOneAttributedOutcome()
		{
			var ended = new List<BotLeaseEnd<int>>();
			var t = Table();
			t.OnEnded += ended.Add;
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var g);

			Assert.That(t.Release(1, Squad, g, 30), Is.True);
			Assert.That(t.Release(1, Squad, g, 31), Is.False, "the second release finds nothing");
			t.Prune(40, _ => true);

			Assert.That(ended, Has.Count.EqualTo(1));
			Assert.That(ended[0], Is.EqualTo(new BotLeaseEnd<int>(1, Squad, g, BotLeaseEndReason.Released, 30)));

			// Expiry is also one outcome, however often the prune runs.
			t.TryClaim(2, Squad, BotLeasePurpose.Scout, 100, 10, out var g2);
			t.Prune(200, _ => false);
			t.Prune(300, _ => false);
			Assert.That(ended.Count(e => e.Key == 2), Is.EqualTo(1));
			Assert.That(ended.Single(e => e.Key == 2), Is.EqualTo(new BotLeaseEnd<int>(2, Squad, g2, BotLeaseEndReason.Expired, 200)));
		}

		[Test]
		public void TransferPreemptAndDeadUnitsEachReportOneEnd()
		{
			var ended = new List<BotLeaseEnd<int>>();
			var t = Table();
			t.OnEnded += ended.Add;
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var a);
			t.TryClaim(2, Squad, BotLeasePurpose.Squad, 10, 0, out var b);
			t.TryClaim(3, Squad, BotLeasePurpose.Squad, 10, 0, out var c);
			t.Transfer(1, Protection, BotLeasePurpose.Mission, 20, 0);
			t.Preempt(2, Protection, BotLeasePurpose.Emergency, 20, 0);
			t.Prune(30, k => k == 3);

			Assert.That(ended.Select(e => (e.Key, e.Generation, e.Reason)), Is.EquivalentTo(new[]
			{
				(1, a, BotLeaseEndReason.Transferred),
				(2, b, BotLeaseEndReason.Preempted),
				(3, c, BotLeaseEndReason.Gone),
			}));
		}

		[Test]
		public void SwitchOffKeepsTheOldBehaviourEvenForStaleTokens()
		{
			var t = Table(false);
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var old);
			t.Transfer(1, Squad, BotLeasePurpose.Squad, 20, 0);

			Assert.That(t.Admits(1, Protection, old, 21), Is.True, "nothing is refused with the switch off");
			Assert.That(t.Release(1, Squad, old, 22), Is.True, "a stale release behaves as the legacy release did");
			Assert.That(t.LeaseOf(1, 22), Is.Null);
			Assert.That(old, Is.GreaterThan(0), "generations are still issued and reported");
		}

		[Test]
		public void AnUnversionedCallerIsAdmittedAndTheLegacyReleaseStillWorks()
		{
			var t = Table();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0);
			Assert.That(t.Admits(1, Squad, 0, 11), Is.True, "no token carried: the type-scoped gate decides");
			Assert.That(t.Admits(9, Squad, 77, 11), Is.True, "a free unit is admitted");
			t.Release(1, Squad);
			Assert.That(t.LeaseOf(1, 12), Is.Null);
		}

		[Test]
		public void AnImplementerWithoutTokensIsUnchangedByTheDefaultMembers()
		{
			IBotUnitLeases plain = new PlainLeases();
			Assert.That(plain.TryClaim(null, Squad, BotLeasePurpose.Squad, 0, out var generation), Is.True);
			Assert.That(generation, Is.EqualTo(0));
			Assert.That(plain.TransferLease(null, Protection, BotLeasePurpose.Mission, 0), Is.EqualTo(1));
			Assert.That(plain.Admits(null, Squad, 5), Is.True);
			Assert.That(plain.Release(null, Squad, 5), Is.True);
			Assert.That(BotUnitLeases.Admits(null, null, Squad, 5), Is.True, "no service at all: everything admitted");
		}

		[Test]
		public void SeveralSubscribersAllHearEveryEnd()
		{
			var first = new List<BotLeaseEnd<int>>();
			var second = new List<BotLeaseEnd<int>>();
			var t = Table();
			t.OnEnded += first.Add;
			t.OnEnded += second.Add; // a second subscriber must not replace the first
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var g);
			t.Release(1, Squad, g, 20);

			Assert.That(first, Has.Count.EqualTo(1));
			Assert.That(second, Is.EqualTo(first));
			t.OnEnded -= second.Add;
			t.TryClaim(2, Squad, BotLeasePurpose.Squad, 30, 0, out var g2);
			t.Release(2, Squad, g2, 40);
			Assert.That(first, Has.Count.EqualTo(2));
			Assert.That(second, Has.Count.EqualTo(1));
		}

		[Test]
		public void ReleaseWithoutAGenerationNeverTakesATickForOne()
		{
			var t = Table();
			t.TryClaim(1, Squad, BotLeasePurpose.Squad, 10, 0, out var old);
			t.Transfer(1, Squad, BotLeasePurpose.Squad, 20, 0);

			// The two-argument form is the legacy release (any generation). The generation form needs its tick explicitly,
			// so Release(key, owner, generation) cannot compile and cannot be mistaken for a release at tick `generation`.
			Assert.That(t.Release(1, Squad, old, 30), Is.False, "a stale generation fails closed");
			Assert.That(t.LeaseOf(1, 30), Is.Not.Null);
			t.Release(1, Squad);
			Assert.That(t.LeaseOf(1, 30), Is.Null);
		}

		[Test]
		public void TheNullSafeWrappersPassThroughAndDefaultWithoutAService()
		{
			Assert.That(BotUnitLeases.TryClaim(null, null, Squad, BotLeasePurpose.Squad, 0, out var none), Is.True);
			Assert.That(none, Is.EqualTo(0));
			Assert.That(BotUnitLeases.Release(null, null, Squad, 4), Is.True);
			Assert.That(BotUnitLeases.TransferLease(null, null, Protection, BotLeasePurpose.Mission, 0), Is.EqualTo(1));

			IBotUnitLeases plain = new PlainLeases();
			Assert.That(BotUnitLeases.TryClaim(plain, null, Squad, BotLeasePurpose.Squad, 0, out var g), Is.True);
			Assert.That(g, Is.EqualTo(0));
			Assert.That(BotUnitLeases.Release(plain, null, Squad, 4), Is.True);
			Assert.That(BotUnitLeases.TransferLease(plain, null, Protection, BotLeasePurpose.Mission, 0), Is.EqualTo(1));
		}

		[Test]
		public void McvLeaseBookStampsTheGenerationAndAStaleReleaseKeepsTheNewGrant()
		{
			var book = new McvLeaseBook();
			book.Grant(7, 2, new CPos(10, 10), new CPos(1, 1), 100, 4);
			Assert.That(book.GenerationOf(7), Is.EqualTo(4));

			book.Grant(7, 3, new CPos(20, 20), new CPos(1, 1), 200, 9); // re-granted
			Assert.That(book.Release(7, 4), Is.False, "the old grant's release cannot drop the new one");
			Assert.That(book.FieldOf(7), Is.EqualTo(3));
			Assert.That(book.Release(7, 9), Is.True);

			book.Grant(8, 1, new CPos(5, 5), new CPos(1, 1), 300);
			Assert.That(book.Release(8, 0), Is.True, "an unversioned grant releases as before");
			Assert.That(book.Holds(8), Is.False);
		}

		[Test]
		public void TheRowIsDefaultOffInCodeRegisteredAndOnInGeneric()
		{
			Assert.That(AblationIds.LeaseGenerationTokens, Is.EqualTo("lease_generation_tokens"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.LeaseGenerationTokens));

			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly bool LeaseGenerationTokens = false;"), "default off in code");
			Assert.That(registry, Does.Contain("Info.LeaseGenerationTokens && !ablateTokens.Off(player, AblationIds.LeaseGenerationTokens)"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, "\t\tLeaseGenerationTokens: true\n").Count, Is.EqualTo(1),
				"armed once, in the genericbot registry block");
			Assert.That(yaml, Does.Contain("\tBotUnitLeaseRegistry:\n\t\tEnforceAtOrderGate: true\n\t\tLeaseGenerationTokens: true\n"));
		}

		sealed class PlainLeases : IBotUnitLeases
		{
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public void Release(Actor actor, string owner) { }
			public bool IsClaimedByOther(Actor actor, string owner) => false;
			public BotLease? LeaseOf(Actor actor) => null;
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => true;
		}
	}
}
