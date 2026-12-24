#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.CA
{
	/// <summary>
	/// PERF-UB-SHARED-LISTS-01: a number per world that changes with every actor that enters or leaves it. An owner change does both
	/// (Actor.ChangeOwnerSync), so a list built from the world's actors is still true while the number is the same.
	/// </summary>
	public static class WorldActorStamp
	{
		sealed class Counter
		{
			public int Value;
		}

		// The world holds the handlers and the handlers hold only the counter: the weak key lets both be collected with the world.
		static readonly ConditionalWeakTable<World, Counter> Counters = new();

		public static int Of(World world)
		{
			return Counters.GetValue(world, static w =>
			{
				var counter = new Counter();
				w.ActorAdded += _ => counter.Value++;
				w.ActorRemoved += _ => counter.Value++;
				return counter;
			}).Value;
		}
	}

	/// <summary>PERF-UB-SHARED-LISTS-01: a list that is built again only when its stamp has changed. World-free, so the tests can drive it.</summary>
	public sealed class StampedList<TKey, TItem>(Func<TKey, TItem[]> scan)
	{
		TItem[] items;
		int builtFor;

		public TItem[] Get(TKey key, int stamp)
		{
			if (items == null || builtFor != stamp)
			{
				items = scan(key);
				builtFor = stamp;
			}

			return items;
		}
	}

	/// <summary>
	/// PERF-UB-SHARED-LISTS-01: chains through the shared per-tick queue array, one per owner and one per owner and type, each in the order of the array.
	/// They are built once per array (= once per tick for all bots) and again when an actor entered or left the world in between.
	/// It holds world state only. A reader still tests the owner and Enabled of every queue itself, as before. World-free, so the tests can drive it.
	/// </summary>
	internal sealed class SharedQueueIndex<TOwner, TQueue>(Func<TQueue, TOwner> ownerOf, Func<TQueue, string> typeOf) where TOwner : class
	{
		readonly Dictionary<TOwner, int> firstOfOwner = new();
		readonly Dictionary<(TOwner Owner, string Type), int> firstOfType = new();
		TQueue[] source;
		int builtFor;
		int[] nextOfOwner;
		int[] nextOfType;

		public Chain OfOwner(TQueue[] queues, int stamp, TOwner owner)
		{
			Refresh(queues, stamp);
			return new Chain(queues, nextOfOwner, firstOfOwner.TryGetValue(owner, out var first) ? first : -1);
		}

		public Chain OfType(TQueue[] queues, int stamp, TOwner owner, string type)
		{
			Refresh(queues, stamp);
			return new Chain(queues, nextOfType, firstOfType.TryGetValue((owner, type), out var first) ? first : -1);
		}

		void Refresh(TQueue[] queues, int stamp)
		{
			if (ReferenceEquals(source, queues) && builtFor == stamp)
				return;

			// New link arrays every time: a chain that is still being read keeps the ones it started with.
			source = null;
			firstOfOwner.Clear();
			firstOfType.Clear();
			nextOfOwner = new int[queues.Length];
			nextOfType = new int[queues.Length];

			// From the back, so every chain runs in the order of the array.
			for (var i = queues.Length - 1; i >= 0; i--)
			{
				var owner = ownerOf(queues[i]);
				if (owner == null)
					continue;

				var key = (owner, typeOf(queues[i]));
				nextOfOwner[i] = firstOfOwner.TryGetValue(owner, out var next) ? next : -1;
				nextOfType[i] = firstOfType.TryGetValue(key, out next) ? next : -1;
				firstOfOwner[owner] = i;
				firstOfType[key] = i;
			}

			source = queues;
			builtFor = stamp;
		}

		public readonly struct Chain
		{
			readonly TQueue[] queues;
			readonly int[] next;
			readonly int first;

			public Chain(TQueue[] queues, int[] next, int first)
			{
				this.queues = queues;
				this.next = next;
				this.first = first;
			}

			public Enumerator GetEnumerator() => new(queues, next, first);
		}

		public struct Enumerator
		{
			readonly TQueue[] queues;
			readonly int[] next;
			int current;
			int upcoming;

			public Enumerator(TQueue[] queues, int[] next, int first)
			{
				this.queues = queues;
				this.next = next;
				current = -1;
				upcoming = first;
			}

			public bool MoveNext()
			{
				if (upcoming < 0)
					return false;

				current = upcoming;
				upcoming = next[current];
				return true;
			}

			public readonly TQueue Current => queues[current];
		}
	}
}
