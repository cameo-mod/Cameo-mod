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
	// M2-e E2 (M2E_LANES_IDLE_TRISTATE_DESIGN_01 section 2.1 + design 02 K1/K2), registry half: the Idle purpose and the "Idle yields" rule of the lease table. World-free (the production
	// table). The squad manager's side (the pool lease reads and the heartbeat) is pinned in BotIdlePoolLeaseTest.
	[TestFixture]
	public sealed class BotIdleYieldTest
	{
		const string Pool = "SquadManagerBotModuleCA";
		const string Scout = "ScoutBotModule";
		const string Beacon = "BeaconResponderBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static BotLeaseTable<int> Table(out List<BotLeaseEnd<int>> ends)
		{
			var t = new BotLeaseTable<int>(true, 0);
			var list = new List<BotLeaseEnd<int>>();
			t.OnEnded += list.Add;
			ends = list;
			return t;
		}

		[Test]
		public void AnyOtherOwnerTakesAnIdleHeldUnitAndTheIdleLeaseEndsAsTaken()
		{
			var t = Table(out var ends);
			Assert.That(t.TryClaim(1, Pool, BotLeasePurpose.Idle, 10, 90, out var idleToken, out var none), Is.True);
			Assert.That(none, Is.Null, "a fresh claim yields nothing");

			Assert.That(t.TryClaim(1, Scout, BotLeasePurpose.Scout, 20, 100, out var token, out var yielded), Is.True);
			Assert.That(yielded, Is.Not.Null);
			Assert.That(yielded.Value.Owner, Is.EqualTo(Pool));
			Assert.That(yielded.Value.Purpose, Is.EqualTo(BotLeasePurpose.Idle));
			Assert.That(token, Is.Not.EqualTo(idleToken), "a new lease, a new token");
			Assert.That(t.LeaseOf(1, 20).Value.Owner, Is.EqualTo(Scout));
			Assert.That(ends, Has.Count.EqualTo(1));
			Assert.That((ends[0].Owner, ends[0].Generation, ends[0].Reason), Is.EqualTo((Pool, idleToken, BotLeaseEndReason.Taken)));
		}

		[Test]
		public void EveryPurposeOtherThanIdleStillRefusesAnotherOwner()
		{
			foreach (var purpose in new[] { BotLeasePurpose.Squad, BotLeasePurpose.Scout, BotLeasePurpose.Beacon, BotLeasePurpose.Harvest, BotLeasePurpose.Emergency })
			{
				var t = Table(out var ends);
				Assert.That(t.TryClaim(1, Pool, purpose, 0, 100, out _, out _), Is.True);
				Assert.That(t.TryClaim(1, Beacon, BotLeasePurpose.Beacon, 5, 100, out var token, out var yielded), Is.False, purpose.ToString());
				Assert.That((token, yielded), Is.EqualTo((0L, (BotLease?)null)));
				Assert.That(ends, Is.Empty);
			}
		}

		[Test]
		public void AnIdleLeaseIsNoClaimAgainstAnyoneButItself()
		{
			var t = Table(out _);
			t.TryClaim(1, Pool, BotLeasePurpose.Idle, 0, 100, out _, out _);
			Assert.That(t.IsClaimedByOther(1, Scout, 5), Is.False, "every other module reads the pooled unit as unclaimed");
			Assert.That(t.IsClaimedByOther(1, Beacon, 5), Is.False);
			Assert.That(t.IsClaimedByOther(1, Pool, 5), Is.False, "the pool never claims against itself");

			var s = Table(out _);
			s.TryClaim(1, Pool, BotLeasePurpose.Squad, 0, 100, out _, out _);
			Assert.That(s.IsClaimedByOther(1, Scout, 5), Is.True, "a Squad lease is a real claim");
		}

		[Test]
		public void SameOwnerPoolToSquadIsAReplacementNotATakeover()
		{
			// K2: the pool's own Begin to a Squad lease is the same owner: no yield, nothing for the registry to announce.
			var t = Table(out var ends);
			t.TryClaim(1, Pool, BotLeasePurpose.Idle, 0, 100, out var idleToken, out _);
			Assert.That(t.TryClaim(1, Pool, BotLeasePurpose.Squad, 10, 100, out var squadToken, out var yielded), Is.True);
			Assert.That(yielded, Is.Null, "yielded is reported only for another owner's claim");
			Assert.That(squadToken, Is.Not.EqualTo(idleToken));
			Assert.That(ends, Has.Count.EqualTo(1));
			Assert.That(ends[0].Reason, Is.EqualTo(BotLeaseEndReason.Released), "a purpose change by the same owner is a release, never Taken");
		}

		[Test]
		public void AnExpiredIdleLeaseIsExpiryNotAYield()
		{
			var t = Table(out var ends);
			t.TryClaim(1, Pool, BotLeasePurpose.Idle, 0, 30, out _, out _);
			Assert.That(t.TryClaim(1, Scout, BotLeasePurpose.Scout, 50, 100, out _, out var yielded), Is.True);
			Assert.That(yielded, Is.Null);
			Assert.That(ends, Has.Count.EqualTo(1));
			Assert.That(ends[0].Reason, Is.EqualTo(BotLeaseEndReason.Expired));
		}

		[Test]
		public void AnIdleHolderRenewsAsItsOwnLeaseAndKeepsTheToken()
		{
			var t = Table(out var ends);
			t.TryClaim(1, Pool, BotLeasePurpose.Idle, 0, 90, out var token, out _);
			Assert.That(t.TryRenewExpected(1, Pool, token, BotLeasePurpose.Idle, 30, 90), Is.True);
			Assert.That(t.LeaseOf(1, 31).Value.Token, Is.EqualTo(token));
			Assert.That(t.LeaseOf(1, 31).Value.ExpiresTick, Is.EqualTo(120));
			Assert.That(ends, Is.Empty);
		}

		[Test]
		public void TheIdleSwitchAndTheEnumValuesAreWiredAsDesigned()
		{
			var contract = Source("mods/CA/Traits/BotModules/IBotUnitLeases.cs");
			Assert.That(contract, Does.Contain("Harvest, Idle }"), "Idle is the last purpose");
			Assert.That(contract, Does.Contain("Preempted, Transferred, Taken }"), "Taken is the last end reason");
			Assert.That(contract, Does.Contain("bool IdlePoolLeaseOn => false;"));

			var reg = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(reg, Does.Contain("public readonly bool IdlePoolLease = false;"), "off in code, armed in yaml");
			Assert.That(reg, Does.Contain("public bool IdlePoolLeaseOn => Info.IdlePoolLease;"));
			Assert.That(reg, Does.Contain("var yields = held && l.Owner != owner && l.Purpose == BotLeasePurpose.Idle;"));
			Assert.That(reg, Does.Contain("TellPreempted(actor, idle.Owner, owner, purpose);"), "the pool's owner is told like any holder whose unit was taken");
			Assert.That(reg, Does.Contain("&& l.Owner != owner && l.Purpose != BotLeasePurpose.Idle;"));
		}
	}
}
