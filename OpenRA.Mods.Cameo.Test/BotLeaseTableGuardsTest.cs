#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH slice G (S13 L1/L2, design 525eef96): two latent lease-table cases, and the "store first, then notify" order.
	[TestFixture]
	public sealed class BotLeaseTableGuardsTest
	{
		static BotLeaseTable<int> TwoExpired()
		{
			var t = new BotLeaseTable<int>();
			t.TryClaim(1, "a", BotLeasePurpose.Scout, 0, 50);
			t.TryClaim(2, "a", BotLeasePurpose.Scout, 0, 50);
			return t;
		}

		[Test]
		public void PruneKeepsALeaseAHandlerClaimedDuringTheSweep()
		{
			// L1: the handler of the first expiry claims the OTHER key, which is still waiting in the sweep with its old, expired lease.
			var t = TwoExpired();
			var ends = new List<BotLeaseEnd<int>>();
			var claimed = 0;
			t.OnEnded += end =>
			{
				ends.Add(end);
				if (claimed != 0)
					return;

				claimed = end.Key == 1 ? 2 : 1;
				Assert.That(t.TryClaim(claimed, "b", BotLeasePurpose.Crate, 100, 50), Is.True);
			};

			var (expired, gone) = t.Prune(100, _ => false);

			Assert.That(claimed, Is.Not.EqualTo(0));
			Assert.That(t.LeaseOf(claimed, 100)?.Owner, Is.EqualTo("b"), "the lease made during the sweep is still there");
			Assert.That(t.Count, Is.EqualTo(1));
			Assert.That((expired, gone), Is.EqualTo((1, 0)), "the sweep ended one lease; the claim ended the other");
			Assert.That(ends.Select(e => e.Key).OrderBy(k => k), Is.EqualTo(new[] { 1, 2 }), "each old lease ended exactly once");
			Assert.That(ends.All(e => e.Owner == "a" && e.Reason == BotLeaseEndReason.Expired), Is.True, "no end is reported for the new lease");
		}

		[Test]
		public void PruneSkipsAKeyAHandlerReleasedDuringTheSweep()
		{
			var t = TwoExpired();
			var ends = new List<BotLeaseEnd<int>>();
			var released = false;
			t.OnEnded += end =>
			{
				ends.Add(end);
				if (released)
					return;

				released = true;
				t.Release(end.Key == 1 ? 2 : 1, "a");
			};

			var (expired, gone) = t.Prune(100, _ => false);

			Assert.That(t.Count, Is.EqualTo(0));
			Assert.That((expired, gone), Is.EqualTo((1, 0)));
			Assert.That(ends.Count, Is.EqualTo(2), "the released lease is not ended a second time by the sweep");

			// Code Monkey review 83c56eca, finding 6: one end event per key, each with its own reason (the sweep's Expired, then the handler's Released).
			Assert.That(ends[0].Reason, Is.EqualTo(BotLeaseEndReason.Expired));
			Assert.That(ends[1].Reason, Is.EqualTo(BotLeaseEndReason.Released));
			Assert.That(ends[1].Key, Is.Not.EqualTo(ends[0].Key));
			Assert.That(ends.FindAll(e => e.Key == ends[1].Key).Count, Is.EqualTo(1), "the key the handler released has exactly one end event");
		}

		[Test]
		public void PruneWithoutAHandlerIsUnchanged()
		{
			var t = TwoExpired();
			t.TryClaim(3, "c", BotLeasePurpose.Crate, 0, 500);
			t.TryClaim(4, "d", BotLeasePurpose.Crate, 0, 500);

			Assert.That(t.Prune(100, k => k == 4), Is.EqualTo((2, 1)));
			Assert.That(t.Count, Is.EqualTo(1));
			Assert.That(t.LeaseOf(3, 100)?.Owner, Is.EqualTo("c"));
		}

		[Test]
		public void PreemptAllCountsDistinctKeysAgainstTheTokensLeft()
		{
			// Code Monkey review 83c56eca, finding 4: three entries, two distinct keys, two tokens left = admitted. One token left = refused, nothing changed.
			var t = new BotLeaseTable<int>(false, long.MaxValue - 2);
			Assert.That(t.TryPreemptAll(new[] { 1, 1, 2 }, "gate", BotLeasePurpose.Squad, 10, 100, out _, out _), Is.True);
			Assert.That(t.TokensRemaining, Is.EqualTo(0));
			Assert.That(t.LeaseOf(1, 10)?.Owner, Is.EqualTo("gate"));
			Assert.That(t.LeaseOf(2, 10)?.Owner, Is.EqualTo("gate"));

			var shortTable = new BotLeaseTable<int>(false, long.MaxValue - 1);
			Assert.That(shortTable.TryPreemptAll(new[] { 1, 1, 2 }, "gate", BotLeasePurpose.Squad, 10, 100, out _, out _), Is.False);
			Assert.That(shortTable.Count, Is.EqualTo(0));
			Assert.That(shortTable.TokensRemaining, Is.EqualTo(1));
		}

		[Test]
		public void PreemptAllTakesARepeatedKeyOnce()
		{
			// L2: the same key twice in one group.
			var t = new BotLeaseTable<int>();
			t.TryClaim(1, "a", BotLeasePurpose.Scout, 0, 500);
			var before = t.TokensRemaining;

			Assert.That(t.TryPreemptAll(new[] { 1, 1, 2 }, "gate", BotLeasePurpose.Squad, 10, 100, out var previous, out var ends), Is.True);

			Assert.That(previous, Is.EqualTo(new[] { "a", "a", null }), "the repeat reports the first answer, not the new owner");
			Assert.That(before - t.TokensRemaining, Is.EqualTo(2), "one token per distinct key");
			Assert.That(ends.Count, Is.EqualTo(1), "one ended event: the old lease of key 1");
			Assert.That(ends[0].Owner, Is.EqualTo("a"));
			Assert.That(ends[0].Reason, Is.EqualTo(BotLeaseEndReason.Preempted));
			Assert.That(t.LeaseOf(1, 10)?.Owner, Is.EqualTo("gate"));
			Assert.That(t.LeaseOf(2, 10)?.Owner, Is.EqualTo("gate"));
		}

		[Test]
		public void PreemptAllOfDistinctKeysIsUnchanged()
		{
			var t = new BotLeaseTable<int>();
			t.TryClaim(1, "a", BotLeasePurpose.Scout, 0, 500);
			t.TryClaim(2, "gate", BotLeasePurpose.Squad, 0, 500);
			var before = t.TokensRemaining;

			Assert.That(t.TryPreemptAll(new[] { 1, 2, 3 }, "gate", BotLeasePurpose.Squad, 10, 100, out var previous, out var ends), Is.True);

			// Key 2 was the same owner's lease from an EARLIER call: it is preempted as before (new token, ended event), not taken for a repeat.
			Assert.That(previous, Is.EqualTo(new[] { "a", "gate", null }));
			Assert.That(before - t.TokensRemaining, Is.EqualTo(3));
			Assert.That(ends.Count, Is.EqualTo(2));
		}

		[Test]
		public void HandlersSeeTheStoredStateOnTransferPreemptAllAndPrune()
		{
			// S13 2B: the table is changed first, the ended event comes after.
			var t = new BotLeaseTable<int>();
			var seen = new List<string>();
			t.OnEnded += end => seen.Add(end.Key + ":" + (t.LeaseOf(end.Key, end.Tick)?.Owner ?? "none") + "/" + (t.LeaseOf(2, end.Tick)?.Owner ?? "none"));

			t.TryClaim(1, "a", BotLeasePurpose.Scout, 0, 500);
			t.TryClaim(2, "a", BotLeasePurpose.Scout, 0, 500);

			Assert.That(t.Transfer(1, "b", BotLeasePurpose.Mission, 10, 500), Is.GreaterThan(0));
			Assert.That(seen, Is.EqualTo(new[] { "1:b/a" }), "the handler sees the new owner");

			seen.Clear();
			Assert.That(t.TryPreemptAll(new[] { 1, 2 }, "gate", BotLeasePurpose.Squad, 20, 30, out _), Is.True);
			Assert.That(seen, Is.EqualTo(new[] { "1:gate/gate", "2:gate/gate" }), "the whole group is stored before the first event");

			seen.Clear();
			t.Prune(60, _ => false);
			Assert.That(seen.Count, Is.EqualTo(2));
			Assert.That(seen.All(s => s.Contains(":none/")), Is.True, "the ended lease is already removed");
		}
	}
}
