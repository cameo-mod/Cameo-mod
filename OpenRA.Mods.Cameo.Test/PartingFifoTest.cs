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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PartingFifoTest
	{
		const string Owner = "GarrisonContestBotModule";
		const BotLeasePurpose Job = BotLeasePurpose.Garrison;

		static BotLease Issue(BotLeaseTable<int> table, int key, int now, int duration)
		{
			Assert.That(table.TryClaim(key, Owner, Job, now, duration, out _, out _, out var lease), Is.True);
			return lease;
		}

		[Test]
		public void ExpiryWhileDeferredLeavesSuccessor()
		{
			var table = new BotLeaseTable<int> { StrictParting = true };
			var book = table.Parting(1);
			var issued = Issue(table, 1, 0, 3201);
			var part = book.Reserve(1, issued, 0);
			var fifo = new LinkedList<int>();
			var node = fifo.AddLast(42);
			book.Attach(node, part);
			Assert.That(book.Detach(node), Is.SameAs(part));
			fifo.RemoveFirst();
			Assert.That(table.TryClaim(1, "Scout", Job, 3199, 2), Is.False);
			fifo.AddFirst(node);
			book.Requeue(part);
			Assert.That(book.Matches(part, 3200), Is.False);
			var replacement = Issue(table, 1, 3200, 25);
			Assert.That(book.Detach(fifo.First), Is.SameAs(part));
			fifo.RemoveFirst();
			Assert.That(book.Close(part, PartingTerminal.Stale, 3201), Is.True);
			Assert.That(table.LeaseOf(1, 3201), Is.EqualTo(replacement));
			Assert.That(book.Outstanding, Is.Zero);
#if CAMEO_DEV_LOGGING
			Assert.That(table.ReleaseNoopNolease, Is.EqualTo(1));
#endif
		}

		[Test]
		public void DuplicateTerminalConsumesOnce()
		{
			var table = new BotLeaseTable<int> { StrictParting = true };
			var book = table.Parting(1);
			var lease = Issue(table, 1, 10, 100);
			var part = book.Reserve(1, lease, 10);
			Assert.That(book.Reserve(1, lease, 10), Is.Null);
			var node = new object();
			book.Attach(node, part);
			book.Detach(node);
			var next = book.Reserve(2, Issue(table, 2, 10, 100), 10);
			Assert.That(next, Is.Not.Null);
			Assert.That(book.Reserve(3, Issue(table, 3, 10, 100), 10), Is.Null);
			Assert.That(book.Close(next, PartingTerminal.Aborted, 10), Is.True);
			Assert.That(table.ReleaseExpected(1, Owner, lease.Token, lease.Revision, 10), Is.EqualTo(PartingReleaseResult.Refused));
			var calls = 0;
			table.OnEnded += _ =>
			{
				calls++;
				Assert.That(book.Outstanding, Is.Zero);
				Assert.That(book.Close(part, PartingTerminal.Evicted, 10), Is.False);
			};
			Assert.That(book.Close(part, PartingTerminal.Refused, 10), Is.True);
			Assert.That(calls, Is.EqualTo(1));
			Assert.That(book.Detach(node), Is.Null);
		}

		[Test]
		public void RevisionChangeAfterStamp()
		{
			var table = new BotLeaseTable<int> { StrictParting = true };
			var book = table.Parting(1);
			var issued = Issue(table, 1, 0, 10);
			var part = book.Reserve(1, issued, 0);
			var stamp = BotOrderStale.Stamp(issued);
			Assert.That(table.BeginMission(1, Owner, issued.Token, 1, 25, out var revision), Is.True);
			Assert.That(BotOrderStale.IsStale(Owner, table.LeaseOf(1, 1), stamp), Is.True);
			Assert.That(book.Matches(part, 1), Is.False);
			Assert.That(book.Close(part, PartingTerminal.Stale, 1), Is.True);
			Assert.That(table.LeaseOf(1, 1).Value.Revision, Is.EqualTo(revision));
		}

		[Test]
		public void ExactTransferDuringFlight()
		{
			var table = new BotLeaseTable<int> { StrictParting = true };
			var book = table.Parting(1);
			var issued = Issue(table, 1, 1, 25);
			var part = book.Reserve(1, issued, 1);
			var node = new object();
			book.Attach(node, part);
			book.Detach(node);
			var moved = table.Transfer(1, Owner, issued.Token, "Scout", Job, 2, 25);
			Assert.That(moved, Is.Positive);
			Assert.That(book.Close(part, PartingTerminal.Issued, 2), Is.True);
			Assert.That(table.LeaseOf(1, 2).Value.Token, Is.EqualTo(moved));
		}
	}
}
