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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// M2-e E1 (M2E_LANES_IDLE_TRISTATE_DESIGN_01 section 1 + design 02 K3): the eligibility verdict BotQualify, its one applier BotMissionLease.Settle and the pure deferral bound
	// BotMissionLease.BoundDeferred. World-free: a fake service over the production lease table (the exact renewal and release checks the registry uses). No module calls them yet
	// (E2, E3 and E4 are their readers).
	[TestFixture]
	public sealed class BotQualifySettleTest
	{
		const string Owner = "SquadManagerBotModule";
		const string Other = "ScoutBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		sealed class Leases : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table = new(true, 0);
			public int Tick;
			public int TokenReleases;
			public int Renewals;

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks) => Table.TryClaim(1, owner, purpose, Tick, ticks);
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks, out long token) => Table.TryClaim(1, owner, purpose, Tick, ticks, out token);
			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(1, Tick);
			public void Release(Actor actor, string owner) => Table.Release(1, owner);

			public bool Release(Actor actor, string owner, long token)
			{
				TokenReleases++;
				return Table.Release(1, owner, token, Tick);
			}

			public bool TryRenewExpected(Actor actor, string owner, long expectedToken, BotLeasePurpose purpose, int ticks)
			{
				Renewals++;
				return Table.TryRenewExpected(1, owner, expectedToken, purpose, Tick, ticks);
			}

			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(1, owner, Tick);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Preempt(1, owner, purpose, Tick, ticks); return true; }
			public bool Transfer(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Transfer(1, owner, purpose, Tick, ticks); return true; }
		}

		static long Hold(Leases l)
		{
			Assert.That(l.TryClaim(null, Owner, BotLeasePurpose.Squad, 100, out var token), Is.True);
			Assert.That(token, Is.Not.EqualTo(0));
			return token;
		}

		[Test]
		public void QualifiedRenewsTheExactLeaseAndMovesTheExpiry()
		{
			var l = new Leases();
			var token = Hold(l);
			l.Tick = 60;

			Assert.That(BotMissionLease.Settle(l, null, Owner, token, BotLeasePurpose.Squad, 100, BotQualify.Qualified), Is.True);
			var held = l.LeaseOf(null);
			Assert.That(held.Value.Token, Is.EqualTo(token), "a renewal keeps the token");
			Assert.That(held.Value.ExpiresTick, Is.EqualTo(160), "the expiry moved by the duration from now");
		}

		[Test]
		public void QualifiedIsRefusedForALeaseThatIsNoLongerTheCapturedOne()
		{
			var l = new Leases();
			var token = Hold(l);
			// The holder's lease ended and another owner took the unit: renewing the captured token must not touch it and must say so.
			l.Table.Release(1, Owner, token, 0);
			Assert.That(l.TryClaim(null, Other, BotLeasePurpose.Scout, 100), Is.True);

			Assert.That(BotMissionLease.Settle(l, null, Owner, token, BotLeasePurpose.Squad, 100, BotQualify.Qualified), Is.False);
			Assert.That(l.LeaseOf(null).Value.Owner, Is.EqualTo(Other));
		}

		[Test]
		public void QualifiedWithTokenZeroIsRefusedByTheService()
		{
			// A caller that never captured a token (0 = unversioned) cannot renew exactly: the table never matches token 0, so Settle reports false and nothing changes.
			var l = new Leases();
			var token = Hold(l);

			Assert.That(BotMissionLease.Settle(l, null, Owner, 0, BotLeasePurpose.Squad, 100, BotQualify.Qualified), Is.False);
			Assert.That(l.LeaseOf(null).Value.Token, Is.EqualTo(token));
		}

		[Test]
		public void DeferredKeepsAValidClaimAndCallsNothing()
		{
			var l = new Leases();
			var token = Hold(l);

			Assert.That(BotMissionLease.Settle(l, null, Owner, token, BotLeasePurpose.Squad, 100, BotQualify.Deferred), Is.True);
			Assert.That((l.Renewals, l.TokenReleases), Is.EqualTo((0, 0)), "Deferred never renews, never releases, never falls back");
			Assert.That(l.LeaseOf(null).Value.Token, Is.EqualTo(token));
		}

		[Test]
		public void InvalidEndsExactlyTheCapturedLeaseOnce()
		{
			var l = new Leases();
			var token = Hold(l);

			Assert.That(BotMissionLease.Settle(l, null, Owner, token, BotLeasePurpose.Squad, 100, BotQualify.Invalid), Is.False);
			Assert.That(l.LeaseOf(null), Is.Null);
			Assert.That(l.TokenReleases, Is.EqualTo(1));

			// Idempotent: a second Invalid for the same (now dead) token releases nothing that exists and cannot end a lease taken since.
			Assert.That(l.TryClaim(null, Other, BotLeasePurpose.Scout, 100), Is.True);
			Assert.That(BotMissionLease.Settle(l, null, Owner, token, BotLeasePurpose.Squad, 100, BotQualify.Invalid), Is.False);
			Assert.That(l.LeaseOf(null).Value.Owner, Is.EqualTo(Other), "another holder's lease is never ended by a stale token");
		}

		[Test]
		public void InvalidWithTokenZeroReleasesNothing()
		{
			var l = new Leases();
			Hold(l);

			Assert.That(BotMissionLease.Settle(l, null, Owner, 0, BotLeasePurpose.Squad, 100, BotQualify.Invalid), Is.False);
			Assert.That(l.TokenReleases, Is.EqualTo(0), "an unversioned token names no lease");
			Assert.That(l.LeaseOf(null), Is.Not.Null);
		}

		[Test]
		public void ANullServiceIsNoContract()
		{
			Assert.That(BotMissionLease.Settle(null, null, Owner, 0, BotLeasePurpose.Squad, 100, BotQualify.Qualified), Is.True);
			Assert.That(BotMissionLease.Settle(null, null, Owner, 0, BotLeasePurpose.Squad, 100, BotQualify.Deferred), Is.True);
			Assert.That(BotMissionLease.Settle(null, null, Owner, 0, BotLeasePurpose.Squad, 100, BotQualify.Invalid), Is.False);
		}

		[Test]
		public void BoundDeferredKeepsUpToTheBoundThenBecomesInvalid()
		{
			var beats = 0;
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3), Is.EqualTo(BotQualify.Deferred));
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3), Is.EqualTo(BotQualify.Deferred));
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3), Is.EqualTo(BotQualify.Deferred), "the bound-th beat is the last one kept");
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3), Is.EqualTo(BotQualify.Invalid), "one more beat: the claim must not park");
			Assert.That(beats, Is.EqualTo(0), "the counter restarts after the expiry");
		}

		[Test]
		public void AnyQualifiedOrInvalidBeatResetsTheCounter()
		{
			var beats = 0;
			BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3);
			BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3);
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Qualified, ref beats, 3), Is.EqualTo(BotQualify.Qualified));
			Assert.That(beats, Is.EqualTo(0));

			BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3);
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Invalid, ref beats, 3), Is.EqualTo(BotQualify.Invalid));
			Assert.That(beats, Is.EqualTo(0));
		}

		[Test]
		public void ABoundOfZeroKeepsNoDeferral()
		{
			var beats = 0;
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 0), Is.EqualTo(BotQualify.Invalid));
		}

		[Test]
		public void SettleAndTheEnumLiveInTheLeaseContractAndExistingEnumsKeepTheirNames()
		{
			var contract = Source("mods/CA/Traits/BotModules/IBotUnitLeases.cs");
			Assert.That(contract, Does.Contain("public enum BotQualify { Qualified, Deferred, Invalid }"));
			Assert.That(contract, Does.Contain("public enum BotLeasePurpose { Squad, Scout, Beacon, Capture, Engineer, Crate, McvExpansion, Mission, Emergency, Repair, Garrison, Harvest, Idle }"), "E1 adds no purpose; Idle (E2) goes last so every value keeps its number");
			Assert.That(Source("mods/CA/TraitsInterfaces.cs"), Does.Contain("public enum BotOrderOutcome { LocallyQueued, Deferred, RefusedLocally, IssuedToWorld }"));
			Assert.That(Source("mods/CA/Traits/BotModules/BotMissionLease.cs"), Does.Contain("public static bool Settle(IBotUnitLeases leases, Actor actor, string owner, long token, BotLeasePurpose purpose, int durationTicks, BotQualify verdict)"));
		}
	}
}
