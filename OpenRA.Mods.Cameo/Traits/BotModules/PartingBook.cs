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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public enum PartingTerminal { Issued, Refused, Stale, CommitFailed, Evicted, Aborted, DispatchUnknown }

	// The linked list remains the sole order queue. This index owns no order or admission timer.
	public sealed class PartingBook<TKey>
	{
		public sealed class Ticket
		{
			internal Ticket(TKey unit, BotLease issued)
			{
				Unit = unit;
				Issued = issued;
			}

			internal readonly TKey Unit;
			internal readonly BotLease Issued;
			internal object Node;
			internal bool Detached;
			internal bool Deferred;
			internal bool Entered;
			internal bool Returned;
			internal bool Closed;
		}

		readonly Dictionary<object, Ticket> nodes = new();
		readonly Dictionary<(TKey, long), Ticket> pending = new();
		readonly BotLeaseTable<TKey> table;
		readonly int capacity;

		internal PartingBook(BotLeaseTable<TKey> table, int capacity)
		{
			this.table = table;
			this.capacity = capacity;
		}

		public int Outstanding => pending.Count;
#if CAMEO_DEV_LOGGING
		public long Accepted { get; private set; }
		public long Rejected { get; private set; }
		public long Deferred { get; private set; }
		public long DeferredEvicted { get; private set; }
		public long[] Outcomes { get; } = new long[7];
#endif

		public bool Matches(Ticket ticket, int now) =>
			ticket != null && !ticket.Closed && table.Marked(ticket.Unit, ticket.Issued.Owner)
			&& table.LeaseOf(ticket.Unit, now) is BotLease live && live.Token == ticket.Issued.Token
			&& live.Purpose == ticket.Issued.Purpose && live.Revision == ticket.Issued.Revision;

		internal bool Reserved(TKey key, long token, int revision) =>
			pending.TryGetValue((key, token), out var part) && part.Issued.Revision == revision;

		public Ticket Reserve(TKey key, BotLease issued, int now)
		{
			var part = new Ticket(key, issued);
			// One detached or provisional ticket beyond the FIFO capacity, never one per callback.
			if (pending.Count > capacity || issued.Token <= 0 || !Matches(part, now)
				|| !pending.TryAdd((key, issued.Token), part))
			{
#if CAMEO_DEV_LOGGING
				Rejected++;
#endif
				return null;
			}

#if CAMEO_DEV_LOGGING
			Accepted++;
#endif
			return part;
		}

		public void Attach(object node, Ticket part)
		{
			if (part.Node != null || part.Closed || !pending.TryGetValue((part.Unit, part.Issued.Token), out var t) || t != part)
				throw new InvalidOperationException("Parting node already bound or invalid.");

			nodes.Add(node, part);
			part.Node = node;
		}

		public Ticket Detach(object node)
		{
			if (!nodes.TryGetValue(node, out var part))
				return null;
			if (part.Detached)
				throw new InvalidOperationException("Recursive parting drain.");

			part.Detached = true;
			return part;
		}

		public void Requeue(Ticket part)
		{
			if (!part.Detached || part.Closed)
				throw new InvalidOperationException("No detached ticket.");

			part.Detached = false;
			part.Deferred = true;
#if CAMEO_DEV_LOGGING
			Deferred++;
#endif
		}

		public bool Close(Ticket part, PartingTerminal reason, int now)
		{
			if (part == null || part.Closed || !pending.TryGetValue((part.Unit, part.Issued.Token), out var current) || current != part)
				return false;

			part.Closed = true;
			pending.Remove((part.Unit, part.Issued.Token));
			if (part.Node != null)
				nodes.Remove(part.Node);
#if CAMEO_DEV_LOGGING
			Outcomes[(int)reason]++;
			if (reason == PartingTerminal.Evicted && part.Deferred)
				DeferredEvicted++;
#endif
			// The original assignment is the only credential. Expiry never extends to the terminal tick.
			table.ReleaseExpected(part.Unit, part.Issued.Owner, part.Issued.Token, part.Issued.Revision, now);
			return true;
		}
	}
}
