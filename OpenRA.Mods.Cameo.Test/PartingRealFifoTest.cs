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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PartingRealFifoTest
	{
		const string Owner = "GarrisonContestBotModule";
		const BotLeasePurpose Job = BotLeasePurpose.Garrison;
		const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

		sealed class Hooks : IBotOrderDisposition, IBotActionBudget
		{
			public Action Eviction;
			public Action Attempt;
			public int ActionsInWindow => 0;
			public int ActionsThisTick => 0;
			public int AttentionInUse => 0;
			public bool TryConsumeAttention(object decisionPoint) => false;

			public bool TryConsumeActions(int count = 1)
			{
				Attempt?.Invoke();
				return false;
			}

			public void OrderDisposition(Order order, BotOrderOutcome outcome)
			{
				if (outcome == BotOrderOutcome.RefusedLocally)
					Eviction();
			}
		}

		// Isolate the actual list, enqueue, disposition tracker, gate budget and drain.
		// The world is deliberately inert. No path in this fixture may reach IssueOrder.
		sealed class Harness
		{
			public readonly Actor Unit = Blank<Actor>();
			public readonly BotLeaseTable<Actor> Table = new(true) { StrictParting = true };
			public readonly PartingBook<Actor> Book;
			public readonly Hooks Events = new();
			public readonly BotOrderDispositionTracker Tracker = new();
			readonly ModularBot bot = Blank<ModularBot>();
			readonly World world = Blank<World>();
			public void Tick(int tick) => typeof(World).GetProperty("WorldTick", Flags).SetValue(world, tick);
			readonly LinkedList<(Order, string, bool, BotOrderStamps<Actor>, int)> list = new();

			static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
			static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Flags).SetValue(obj, value);

			public Harness()
			{
				Book = Table.Parting(1);
				var info = Blank<ModularBotInfo>();
				Set(info, "MaxQueuedOrders", 1);
				Set(info, "MinOrderQuotientPerTick", 1);
				Set(bot, "info", info);
				Set(bot, "world", world);
				Set(bot, "player", Blank<Player>());
				Set(bot, "orders", list);
				Set(bot, "trackedOrders", Tracker);
				Set(bot, "parts", Book);
				Set(bot, "actionBudget", Events);
				// Blank bypasses the leaseConflicts initializer. Drain reads it in both builds.
				var limiter = typeof(ModularBot).GetField("leaseConflicts", Flags);
				limiter.SetValue(bot, Activator.CreateInstance(limiter.FieldType, true));
			}

			public object Head => list.First;
			public void Drain() => typeof(ModularBot).GetMethod("DrainOrders", Flags).Invoke(bot, null);

			public void Add(Order order, PartingBook<Actor>.Ticket ticket = null)
			{
				(Order, string, bool, BotOrderStamps<Actor>, int) item = (order, Owner, false, null, 0);
				typeof(ModularBot).GetMethod("Enqueue", Flags).Invoke(bot, new object[] { item, ticket });
			}

			public BotLease Issue()
			{
				Assert.That(Table.TryClaim(Unit, Owner, Job, 0, 100, out _, out _, out var issued), Is.True);
				return issued;
			}
		}

		[Test]
		public void ObserverSameOwnerSamePurposeDuringPin()
		{
			var h = new Harness();
			var first = new Order("StartProduction", null, false);
			Assert.That(h.Tracker.Register(first, h.Events), Is.True);
			h.Add(first);
			var issued = h.Issue();
			var ticket = h.Book.Reserve(h.Unit, issued, 0);
			var count = 0;
			h.Events.Eviction = () =>
			{
				count++;
				Assert.That(h.Table.ReleaseExpected(h.Unit, Owner, issued.Token, issued.Revision, 0), Is.EqualTo(PartingReleaseResult.Refused));
				Assert.That(h.Issue().Token, Is.EqualTo(issued.Token));
			};
			h.Add(new Order("Stop", h.Unit, false), ticket);
			Assert.That(count, Is.EqualTo(1));
			var head = h.Head;
			h.Drain();
			Assert.That(h.Head, Is.SameAs(head));
			Assert.That(h.Book.Outstanding, Is.EqualTo(1));
			h.Add(new Order("Move", null, false));
			Assert.That(h.Book.Outstanding, Is.Zero);
			Assert.That(h.Table.LeaseOf(h.Unit, 0), Is.Null);
#if CAMEO_DEV_LOGGING
			Assert.That(h.Table.ReleaseRefusedPinned, Is.EqualTo(1));
			Assert.That(h.Book.DeferredEvicted, Is.EqualTo(1));
			Assert.That(h.Book.Outcomes[(int)PartingTerminal.Evicted], Is.EqualTo(1));
#endif
		}

		[Test]
		public void ExpiryWhileDeferredLeavesSuccessor()
		{
			var h = new Harness();
			var issued = h.Issue();
			var ticket = h.Book.Reserve(h.Unit, issued, 0);
			h.Add(new Order("Stop", h.Unit, false), ticket);
			h.Drain();
			h.Tick(100);
			Assert.That(h.Book.Matches(ticket, 100), Is.False);
			Assert.That(h.Table.TryClaim(h.Unit, Owner, Job, 100, 25, out var newer), Is.True);
			Assert.That(newer, Is.GreaterThan(issued.Token));
			h.Drain();
			Assert.That(h.Head, Is.Null);
			Assert.That(h.Book.Close(ticket, PartingTerminal.Stale, 101), Is.False);
			Assert.That(h.Table.LeaseOf(h.Unit, 101).Value.Token, Is.EqualTo(newer));
#if CAMEO_DEV_LOGGING
			Assert.That(h.Table.TicketlessEndRefused, Is.Zero);
			Assert.That(h.Table.ReleaseNoopNolease, Is.EqualTo(1));
#endif
		}

		[Test]
		public void MarkedGoneKeyRefusesRevisionlessRelease()
		{
			var h = new Harness();
			var issued = h.Issue();
			h.Table.IsGone = _ => true;
			Assert.That(h.Table.ReleaseExact(h.Unit, Owner, issued.Token, 1), Is.EqualTo(BotLeaseOutcome.Refused));
#if CAMEO_DEV_LOGGING
			Assert.That(h.Table.TicketlessEndRefused, Is.EqualTo(1));
#endif
		}

		[Test]
		public void ThrowWhileDetachedAbortsAndReleasesOnce()
		{
			var h = new Harness();
			var ticket = h.Book.Reserve(h.Unit, h.Issue(), 0);
			h.Add(new Order("Stop", h.Unit, false), ticket);
			h.Events.Attempt = () => throw new InvalidOperationException("fixture");
			var ex = Assert.Throws<TargetInvocationException>(() => h.Drain());
			Assert.That(ex.InnerException.Message, Is.EqualTo("fixture"));
			Assert.That(h.Head, Is.Null);
			Assert.That(h.Table.LeaseOf(h.Unit, 0), Is.Null);
			Assert.That(h.Book.Outstanding, Is.Zero);
#if CAMEO_DEV_LOGGING
			Assert.That(h.Book.Outcomes[(int)PartingTerminal.Aborted], Is.EqualTo(1));
#endif
		}
	}
}
