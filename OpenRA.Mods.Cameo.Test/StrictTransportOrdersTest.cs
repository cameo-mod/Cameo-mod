#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion


using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class StrictTransportOrdersTest
	{
		[TestCase("LoadCargoBotModuleAS@2", "EnterTransport", true, true)]
		[TestCase("LoadCargoBotModuleAS", "AttackMove", true, false)]
		[TestCase("GarrisonContestBotModule@0", "EnterGarrison", true, true)]
		[TestCase("LoadGarrisonerBotModuleCA", "AttackMove", true, true)]
		[TestCase("GarrisonContestBotModule", "AttackMove", false, false)]
		[TestCase("LoadCargoBotModuleAS", "Stop", false, false)]
		[TestCase("LoadGarrisonerBotModuleCA", "Stop", false, false)]
		[TestCase("GarrisonContestBotModule", "Stop", false, false)]
		[TestCase("GarrisonContestBotModule", "Unload", false, false)]
		[TestCase("ExternalBotOrdersManager", "Unload", false, false)]
		[TestCase("SquadManagerBotModuleCA", "AttackMove", true, false)]
		public void OnlyTransportEntryAndItsGroupedApproachAreStrict(string issuer, string order, bool grouped, bool expected)
		{
			Assert.That(new BotUnitLeaseRegistryInfo().StrictTransportOrders, Is.False);
			Assert.That(new BotUnitLeaseRegistryInfo().StrictParting, Is.False);
			Assert.That((TransportOrderAdmission.OrderIssuer(issuer, order, grouped) != null), Is.EqualTo(expected));
		}

		[TestCase("LoadCargoBotModuleAS", BotLeasePurpose.Mission)]
		[TestCase("LoadGarrisonerBotModuleCA", BotLeasePurpose.Garrison)]
		[TestCase("GarrisonContestBotModule", BotLeasePurpose.Garrison)]
		public void MixedDispatchKeepsValidMembersAndRefusalReturnsTheOtherMember(string issuer, BotLeasePurpose purpose)
		{
			// Unit 2 has a foreign holder when this group is queued. It may not borrow a valid member's stamp.
			var leases = new BotLeaseTable<int>(true);
			Assert.That(leases.TryClaim(1, issuer, purpose, 0, 100), Is.True);
			Assert.That(leases.TryClaim(2, "ScoutBotModule", BotLeasePurpose.Scout, 0, 3), Is.True);
			var stamps = new BotOrderStamps<int>();
			stamps.Add(1, BotOrderStale.Stamp(leases.LeaseOf(1, 0).Value));
			var active = new HashSet<int> { 1, 2 };
			int[] group = [1, 2];
			int[] issued = null;
			var budget = false;
			var gate = new BotOrderGate<int>();
			var refused = new List<int>();

			BotDispatchResult Dispatch() => BotOrderDispatch.Run(
				() => BotOrderGroup.Filter(group, unit => !TransportOrderAdmission.Refuses(issuer, leases.LeaseOf(unit, 1), TransportOrderAdmission.CapturedStamp(stamps, unit))).Members,
				members => members.Length == 0, _ => true, () => budget, _ => true, members => issued = members, _ => { },
				_ =>
				{
					var verdict = gate.Judge(issuer, leases.LeaseOf(2, 1)?.Owner, true, false, null,
						transportRefused: TransportOrderAdmission.Refuses(issuer, leases.LeaseOf(2, 1), TransportOrderAdmission.CapturedStamp(stamps, 2))).Verdict;
					Assert.That(verdict, Is.EqualTo(BotOrderVerdict.Refuse));
					if (RecoverMember(2, issuer, TransportOrderAdmission.CapturedStamp(stamps, 2), leases))
					{
						active.Remove(2);
						refused.Add(2);
					}
				});

			Assert.That(Dispatch(), Is.EqualTo(BotDispatchResult.Deferred));
			Assert.That(active, Is.EquivalentTo(group));
			Assert.That(gate.Refused, Is.Zero);
			budget = true;
			Assert.That(Dispatch(), Is.EqualTo(BotDispatchResult.Issued));
			Assert.That(issued, Is.EqualTo(new[] { 1 }));
			Assert.That(refused, Is.EqualTo(new[] { 2 }));
			Assert.That(active, Is.EquivalentTo(new[] { 1 }));
			Assert.That(leases.LeaseOf(2, 1)?.Owner, Is.EqualTo("ScoutBotModule"));
			Assert.That(leases.TryClaim(2, issuer, purpose, 4, 100), Is.True, "retry after the foreign lease ends");
		}

		[Test]
		public void ARefusedExactLeaseEndsButAReplacementMissionIsPreserved()
		{
			const string Issuer = "LoadCargoBotModuleAS";
			var leases = new BotLeaseTable<int>(true);
			Assert.That(leases.TryClaim(1, Issuer, BotLeasePurpose.Mission, 0, 100), Is.True);
			var stamps = new BotOrderStamps<int>();
			stamps.Add(1, BotOrderStale.Stamp(leases.LeaseOf(1, 0).Value));
			var active = new HashSet<int> { 1 };
			void Recover()
			{
				if (RecoverMember(1, Issuer, TransportOrderAdmission.CapturedStamp(stamps, 1), leases))
					active.Remove(1);
			}
			Recover();
			Assert.That(leases.LeaseOf(1, 1), Is.Null);
			Assert.That(active, Is.Empty);

			Assert.That(leases.TryClaim(1, Issuer, BotLeasePurpose.Mission, 1, 100), Is.True);
			active.Add(1);
			Assert.That(TransportOrderAdmission.Refuses(Issuer, leases.LeaseOf(1, 1), TransportOrderAdmission.CapturedStamp(stamps, 1)), Is.True);
			Recover();
			Assert.That(leases.LeaseOf(1, 1)?.Owner, Is.EqualTo(Issuer));
			Assert.That(active, Is.EquivalentTo(new[] { 1 }));
		}

		[Test]
		public void CapturedStampDoesNotAppearWhenTheUnitGetsAClaimBeforeDrain()
		{
			const string Issuer = "SquadManagerBotModuleCA@3";
			var stamps = new BotOrderStamps<int>();
			stamps.Add(1, new BotLeaseStamp(1, 0));
			Assert.That(TransportOrderAdmission.SquadShadowLane(Issuer, false), Is.True);
			Assert.That(TransportOrderAdmission.SquadShadowLane(Issuer, true), Is.False);
			Assert.That(TransportOrderAdmission.CapturedStamp(stamps, 1), Is.EqualTo(new BotLeaseStamp(1, 0)));
			Assert.That(TransportOrderAdmission.CapturedStamp(stamps, 2), Is.Null);
			var now = new BotLease("SquadManagerBotModuleCA", BotLeasePurpose.Squad, 1, 100, 2);
			Assert.That(TransportOrderAdmission.Refuses("SquadManagerBotModuleCA", now, TransportOrderAdmission.CapturedStamp(stamps, 2)), Is.True);
			Assert.That(TransportOrderAdmission.Refuses(null, now, TransportOrderAdmission.CapturedStamp(stamps, 2)), Is.False);
		}
		[Test]
		public void FullFifoCollectsDifferentWalkersUntilTheIssuerLoopReturns()
		{
			const string Issuer = "GarrisonContestBotModule@0";
			const string IssuerType = "GarrisonContestBotModule";
			var active = new List<int> { 1, 2, 3 };
			var leases = new BotLeaseTable<int>(true);
			foreach (var walker in active)
				Assert.That(leases.TryClaim(walker, IssuerType, BotLeasePurpose.Garrison, 0, 100), Is.True);

			var second = new TransportEviction<int>(2, Issuer, IssuerType, BotOrderStale.Stamp(leases.LeaseOf(2, 0).Value));
			var third = new TransportEviction<int>(3, Issuer, IssuerType, BotOrderStale.Stamp(leases.LeaseOf(3, 0).Value));
			// The first stand-down order evicts walker 2's approach before its own turn in the loop.
			// Its queued entry is evicted next, and is the same recovery notice.
			var fifo = new Queue<TransportEviction<int>?>(new TransportEviction<int>?[] { second, second, third });
			var evictions = new TransportEvictions<int>();
			foreach (var walker in active)
			{
				if (fifo.Dequeue() is { } dropped)
					evictions.Add(dropped);

				fifo.Enqueue(null);
				Assert.That(active, Is.EqualTo(new[] { 1, 2, 3 }));
				Assert.That(leases.LeaseOf(walker, 1), Is.Not.Null);
			}

			Assert.That(evictions.Count, Is.EqualTo(2));
			Assert.That(evictions.Take(), Is.EqualTo(second));
			Assert.That(RecoverMember(second.Unit, second.IssuerType, second.Stamp, leases), Is.True);
			active.Remove(second.Unit);
			Assert.That(evictions.Take(), Is.EqualTo(third));
			Assert.That(RecoverMember(third.Unit, third.IssuerType, third.Stamp, leases), Is.True);
			active.Remove(third.Unit);
			Assert.That(active, Is.EqualTo(new[] { 1 }));
			Assert.That(leases.LeaseOf(2, 1), Is.Null);
			Assert.That(leases.LeaseOf(3, 1), Is.Null);
			Assert.That(evictions.Count, Is.Zero);
		}

		[Test]
		public void DeferredActiveWalkerDoesNotCountTowardTheNextClaimSpareFloor()
		{
			const string Issuer = "GarrisonContestBotModule";
			var leases = new BotLeaseTable<int>(true);
			var claims = new Dictionary<int, HashSet<int>>();
			int[] idle = [1, 2, 3];
			int[] Picks(HashSet<int> active) => idle.Where(unit => !TransportOrderAdmission.AlreadyWalking(active, unit))
				.Skip(1).ToArray();

			Assert.That(Picks(null), Is.EqualTo(new[] { 2, 3 }));
			claims.Add(10, new HashSet<int> { 2 });
			Assert.That(leases.TryClaim(2, Issuer, BotLeasePurpose.Garrison, 0, 100), Is.True);
			var stamp = BotOrderStale.Stamp(leases.LeaseOf(2, 0).Value);
			var refused = false;
			var budget = false;
			BotDispatchResult Dispatch() => BotOrderDispatch.Run(
				() => TransportOrderAdmission.Refuses(Issuer, leases.LeaseOf(2, 1), stamp) ? 0 : 2,
				unit => unit == 0, _ => true, () => budget, _ => true, _ => Assert.Fail("refusal must issue no order"), _ => { },
				unit =>
				{
					// The lease was replaced while the approach was deferred. Preserve the foreign holder.
					refused = unit == 0;
					if (refused && RecoverMember(2, Issuer, stamp, leases))
						claims[10].Remove(2);
				});

			Assert.That(Dispatch(), Is.EqualTo(BotDispatchResult.Deferred));
			Assert.That(refused, Is.False);
			Assert.That(Picks(claims[10]), Is.EqualTo(new[] { 3 }));
			Assert.That(leases.Release(2, Issuer, stamp.Token, 1), Is.True);
			Assert.That(leases.TryClaim(2, "ScoutBotModule", BotLeasePurpose.Scout, 1, 100), Is.True);
			budget = true;
			Assert.That(Dispatch(), Is.EqualTo(BotDispatchResult.Refused));
			Assert.That(refused, Is.True);
			Assert.That(claims[10], Is.Empty);
			Assert.That(leases.LeaseOf(2, 1)?.Owner, Is.EqualTo("ScoutBotModule"));
			// The next scan's housekeeping sees the original empty claim. No second claim holds this walker.
			foreach (var empty in claims.Where(c => c.Value.Count == 0).Select(c => c.Key).ToArray())
				claims.Remove(empty);

			Assert.That(claims, Is.Empty);
		}

		[TestCase(1)]
		[TestCase(8)]
		[TestCase(32)]
		public void WarmedAdmissionAndRecoveryAllocateNoBytesPerMember(int members)
		{
			const string Issuer = "GarrisonContestBotModule@0";
			var lease = new BotLease("GarrisonContestBotModule", BotLeasePurpose.Garrison, 1, 100, 2);
			var stamps = new BotOrderStamps<int>();
			for (var unit = 0; unit < members; unit++)
				stamps.Add(unit, BotOrderStale.Stamp(lease));

			var evictions = new TransportEvictions<int>();
			int CheckMembers()
			{
				var issuerType = TransportOrderAdmission.OrderIssuer(Issuer, "AttackMove", true);
				var accepted = 0;
				for (var unit = 0; unit < members; unit++)
				{
					var stamp = TransportOrderAdmission.CapturedStamp(stamps, unit);
					if (!TransportOrderAdmission.Refuses(issuerType, lease, stamp))
						accepted++;

					evictions.Add(new(unit, Issuer, issuerType, stamp));
				}

				while (evictions.Count != 0)
				{
					var member = evictions.Take();
					if (TransportOrderAdmission.Recovery(member.IssuerType, lease, member.Stamp) == TransportRecovery.ReleaseAndRemove)
						accepted++;
				}

				return accepted;
			}

			Assert.That(CheckMembers(), Is.EqualTo(2 * members));
			var before = GC.GetAllocatedBytesForCurrentThread();
			var result = CheckMembers();
			var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
			Assert.That(result, Is.EqualTo(2 * members));
			Assert.That(bytes, Is.Zero);
		}

		[Test]
		public void EvictedApproachRefusesPairedEntryBeforeDispatch()
		{
			const string Issuer = "GarrisonContestBotModule@0";
			const string Type = "GarrisonContestBotModule";
			var leases = new BotLeaseTable<int>(true);
			Assert.That(leases.TryClaim(1, Type, BotLeasePurpose.Garrison, 0, 100), Is.True);
			var stamp = BotOrderStale.Stamp(leases.LeaseOf(1, 0).Value);
			var notices = new TransportEvictions<int>();
			notices.Add(new(1, Issuer, Type, stamp));
			var active = new HashSet<int> { 1 };
			var rejectedApproach = notices.Take();
			if (RecoverMember(1, rejectedApproach.IssuerType, rejectedApproach.Stamp, leases))
				active.Remove(1);

			Assert.That(active, Is.Empty);
			var sent = false;
			var result = BotOrderDispatch.Run(
				() => TransportOrderAdmission.Refuses(Type, leases.LeaseOf(1, 1), stamp),
				refused => refused, _ => true, () => true, _ => true, _ => sent = true, _ => { }, _ => { });
			Assert.That(result, Is.EqualTo(BotDispatchResult.Refused));
			Assert.That(sent, Is.False);
		}

		[Test]
		public void DisplacementAfterDeferralSettlesBeforeNextHeartbeat()
		{
			const string Type = "GarrisonContestBotModule";
			var leases = new BotLeaseTable<int>(true);
			Assert.That(leases.TryClaim(1, Type, BotLeasePurpose.Garrison, 0, 100), Is.True);
			var stamp = BotOrderStale.Stamp(leases.LeaseOf(1, 0).Value);
			var active = new HashSet<int> { 1 };
			var notices = new TransportEvictions<int>();
			Assert.That(BotOrderDispatch.Run(() => 1, _ => false, _ => true, () => false, _ => true,
				_ => Assert.Fail(), _ => { }, _ => Assert.Fail()), Is.EqualTo(BotDispatchResult.Deferred));
			// A displaced order during reinsertion is handled at dispatch exit, before module ticks.
			notices.Add(new(1, Type + "@0", Type, stamp));
			var displaced = notices.Take();
			if (RecoverMember(displaced.Unit, displaced.IssuerType, displaced.Stamp, leases))
				active.Remove(displaced.Unit);

			foreach (var member in active)
				leases.TryClaim(member, Type, BotLeasePurpose.Garrison, 2, 100);

			Assert.That(active, Is.Empty);
			Assert.That(leases.LeaseOf(1, 2), Is.Null);
		}

		[Test]
		public void DeathRemovesMembershipAndLossDiscardsTheRemainingNotices()
		{
			const string Type = "GarrisonContestBotModule";
			var dead = new HashSet<int>();
			var leases = new BotLeaseTable<int>(true) { IsGone = dead.Contains };
			var active = new HashSet<int> { 1, 2 };
			var notices = new TransportEvictions<int>();
			foreach (var member in active)
			{
				Assert.That(leases.TryClaim(member, Type, BotLeasePurpose.Garrison, 0, 100), Is.True);
				notices.Add(new(member, Type + "@0", Type, BotOrderStale.Stamp(leases.LeaseOf(member, 0).Value)));
			}

			dead.Add(1);
			var ended = notices.Take();
			if (RecoverMember(ended.Unit, ended.IssuerType, ended.Stamp, leases))
				active.Remove(ended.Unit);

			Assert.That(active, Is.EqualTo(new[] { 2 }));
			Assert.That(notices.Count, Is.EqualTo(1));
			notices.Clear();
			Assert.That(notices.Count, Is.Zero);
			Assert.That(leases.LeaseOf(2, 1), Is.Not.Null);
		}

		[Test]
		public void NoticesKeepHighestStampWithoutEndingAnUnnoticedNewerMission()
		{
			const string Type = "GarrisonContestBotModule";
			var leases = new BotLeaseTable<int>(true);
			Assert.That(leases.TryClaim(1, Type, BotLeasePurpose.Garrison, 0, 100), Is.True);
			var first = BotOrderStale.Stamp(leases.LeaseOf(1, 0).Value);
			Assert.That(leases.BeginMission(1, Type, first.Token, 0, 100, out var revision), Is.True);
			var second = new BotLeaseStamp(first.Token, revision);
			var notices = new TransportEvictions<int>();
			var issuer = Type + "@0";
			notices.Add(new(1, issuer, Type, first));
			notices.Add(new(1, Type + "@1", Type, first));
			notices.Add(new(1, issuer, Type, second));
			notices.Add(new(1, issuer, Type, first));
			notices.Add(new(1, issuer, Type, null));
			Assert.That(notices.Count, Is.EqualTo(2));
			var notice = notices.Take();
			Assert.That(notice.Stamp, Is.EqualTo(second));
			Assert.That(notice.Issuer, Is.EqualTo(issuer));
			Assert.That(notices.Take().Issuer, Is.EqualTo(Type + "@1"));
			Assert.That(leases.Release(1, Type, second.Token, 0), Is.True);
			Assert.That(leases.TryClaim(1, Type, BotLeasePurpose.Garrison, 0, 100), Is.True);
			Assert.That(RecoverMember(1, Type, notice.Stamp, leases), Is.False);
			Assert.That(leases.LeaseOf(1, 1).Value.Token, Is.GreaterThan(second.Token));
		}

		[Test]
		public void ManyPayloadsStayAtOneNoticePerActorAndIssuer()
		{
			const int Members = 512;
			const string Type = "GarrisonContestBotModule";
			var notices = new TransportEvictions<int>();
			for (var revision = 0; revision < 8; revision++)
				for (var unit = 0; unit < Members; unit++)
					notices.Add(new(unit, Type + "@0", Type, new BotLeaseStamp(1, revision)));

			Assert.That(notices.Count, Is.EqualTo(Members));
			for (var unit = 0; unit < Members; unit++)
			{
				var notice = notices.Take();
				Assert.That(notice.Unit, Is.EqualTo(unit));
				Assert.That(notice.Stamp, Is.EqualTo(new BotLeaseStamp(1, 7)));
			}

			Assert.That(notices.Count, Is.Zero);
		}

		[TestCase(399, false)]
		[TestCase(400, true)]
		public void IdleWalkerCanBePickedAgainOnlyAfterTheQueueGrace(int age, bool release)
		{
			const int Window = 400;
			const string Issuer = "GarrisonContestBotModule";
			var active = new HashSet<int> { 1 };
			var table = new BotLeaseTable<int>(true);
			Assert.That(table.TryClaim(1, Issuer, BotLeasePurpose.Garrison, 0, 1000), Is.True);
			var renewals = 0;
			var done = GarrisonContestRules.WalkerDone(false, false, true, true, GarrisonContestRules.IdleGraceElapsed(age, Window), () =>
			{
				renewals++;
				return !table.TryClaim(1, Issuer, BotLeasePurpose.Garrison, age, 1000);
			});
			if (done)
			{
				var held = table.LeaseOf(1, age).Value;
				Assert.That(table.Release(1, held.Owner, held.Token, age), Is.True);
				active.Remove(1);
			}

			Assert.That(done, Is.EqualTo(release));
			Assert.That(renewals, Is.EqualTo(release ? 0 : 1));
			Assert.That(table.LeaseOf(1, age).HasValue, Is.EqualTo(!release));
			Assert.That(TransportOrderAdmission.AlreadyWalking(active, 1), Is.EqualTo(!release));
		}

		static bool RecoverMember(int unit, string issuerType, BotLeaseStamp? stamp, BotLeaseTable<int> leases)
		{
			var lease = leases.LeaseOf(unit, 1);
			return TransportOrderAdmission.Recovery(issuerType, lease, stamp) switch
			{
				TransportRecovery.Remove => true,
				TransportRecovery.ReleaseAndRemove => leases.Release(unit, lease.Value.Owner, lease.Value.Token, 1),
				_ => false
			};
		}
	}
}
