#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>What one recorded add found: the unit was in no container, already in this one, or in another one too.</summary>
	public enum SquadMemberAddKind { New, Same, Double }

	/// <summary>
	/// UBA-SQUAD-01 S1 (design 01 9a8956e1): the membership book of one squad manager, engine-free (units are plain
	/// keys, containers are plain references) so tests drive it without a world. It answers "which container holds
	/// this unit" in one lookup. A container is a squad or the idle pool.
	/// S1/S2 use it as a SHADOW of the unit lists: it records every add, remove and clear the manager makes and
	/// changes nothing, so a unit that the lists hold twice is recorded twice and counted (<see cref="Doubles"/>),
	/// never repaired. Membership is a set per container: a unit added twice to one container is held once.
	/// </summary>
	public sealed class SquadMembershipBook<TKey, TContainer>
		where TContainer : class
	{
		readonly Dictionary<TKey, TContainer> first = new();

		// Only units that are in more than one container at once have an entry here (the containers after the first).
		readonly Dictionary<TKey, List<TContainer>> extra = new();
		readonly List<TKey> scratch = new();

		/// <summary>Units held by at least one container.</summary>
		public int Count => first.Count;

		/// <summary>Units held by more than one container right now.</summary>
		public int DoubledNow => extra.Count;

		/// <summary>
		/// UBA-SQUAD-01 S3: told after a unit entered its first container (it was in none) and after it left its last one.
		/// A move between two containers that is written add-then-remove tells neither. Null (the default) = no call, the
		/// S1/S2 shadow. The book is consistent when they run; a handler must not write this book.
		/// </summary>
		public Action<TKey> Entered, Left;

		/// <summary>M2-e S3: as Entered, with the container that took the unit (its first one). Null = no call.</summary>
		public Action<TKey, TContainer> EnteredIn;

		/// <summary>
		/// M2-e S3 must-fix M1: a container dropped a refused unit at the end of its write, and no container holds the unit now. Called
		/// outside Note, after the book entry is gone, so the manager can finish the hand-off the heartbeat would have made. Null = no call.
		/// </summary>
		public Action<TKey> RefusedRemoved;

		/// <summary>Called by a container after its refused unit left it; reports only a unit that no container holds any more.</summary>
		public void RemovedByRefusal(TKey key) => RefusedRemoved?.Invoke(key);

		public int Adds { get; private set; }
		public int Removes { get; private set; }

		/// <summary>How many adds put a unit into a second container while another still held it (cumulative).</summary>
		public int Doubles { get; private set; }

		/// <summary>The container that has held the unit longest among those holding it now.</summary>
		public bool TryGet(TKey key, out TContainer container) => first.TryGetValue(key, out container);

		public bool Contains(TKey key, TContainer container)
		{
			if (!first.TryGetValue(key, out var held))
				return false;

			return ReferenceEquals(held, container) || (extra.TryGetValue(key, out var more) && IndexOf(more, container) >= 0);
		}

		/// <summary>In how many containers the unit is right now.</summary>
		public int ContainerCount(TKey key) =>
			!first.ContainsKey(key) ? 0 : 1 + (extra.TryGetValue(key, out var more) ? more.Count : 0);

		public SquadMemberAddKind Add(TKey key, TContainer container)
		{
			Adds++;
			if (!first.TryGetValue(key, out var held))
			{
				first[key] = container;
				Entered?.Invoke(key);
				EnteredIn?.Invoke(key, container);
				return SquadMemberAddKind.New;
			}

			if (ReferenceEquals(held, container))
				return SquadMemberAddKind.Same;

			if (!extra.TryGetValue(key, out var more))
				extra[key] = more = new List<TContainer>(1);
			else if (IndexOf(more, container) >= 0)
				return SquadMemberAddKind.Same;

			more.Add(container);
			Doubles++;
			return SquadMemberAddKind.Double;
		}

		/// <summary>Records that the container no longer holds the unit. False when it did not hold it.</summary>
		public bool Remove(TKey key, TContainer container)
		{
			if (!first.TryGetValue(key, out var held))
				return false;

			extra.TryGetValue(key, out var more);
			if (ReferenceEquals(held, container))
			{
				var last = more == null;
				if (last)
					first.Remove(key);
				else
				{
					// The next oldest holder becomes the first.
					first[key] = more[0];
					more.RemoveAt(0);
					if (more.Count == 0)
						extra.Remove(key);
				}

				Removes++;
				if (last)
					Left?.Invoke(key);

				return true;
			}

			var i = more == null ? -1 : IndexOf(more, container);
			if (i < 0)
				return false;

			more.RemoveAt(i);
			if (more.Count == 0)
				extra.Remove(key);

			Removes++;
			return true;
		}

		/// <summary>Records that the container was emptied (a list Clear, a dissolved squad). Returns how many units it held.</summary>
		public int Clear(TContainer container)
		{
			scratch.Clear();
			foreach (var kv in first)
				if (ReferenceEquals(kv.Value, container) || (extra.TryGetValue(kv.Key, out var more) && IndexOf(more, container) >= 0))
					scratch.Add(kv.Key);

			foreach (var key in scratch)
				Remove(key, container);

			var n = scratch.Count;
			scratch.Clear();
			return n;
		}

		/// <summary>Forgets a unit everywhere (dead, lost). Returns in how many containers it was.</summary>
		public int Forget(TKey key)
		{
			var n = ContainerCount(key);
			first.Remove(key);
			extra.Remove(key);
			Removes += n;
			if (n > 0)
				Left?.Invoke(key);

			return n;
		}

		/// <summary>
		/// Compares the book with the real lists of one container: the count of units the list holds and the book does
		/// not, plus those the book holds and the list does not. 0 = every write to that list went through the book.
		/// </summary>
		public int Mismatches(TContainer container, IEnumerable<TKey> actual)
		{
			var seen = new HashSet<TKey>();
			var missing = 0;
			foreach (var key in actual)
				if (seen.Add(key) && !Contains(key, container))
					missing++;

			var stale = 0;
			foreach (var kv in first)
				if (!seen.Contains(kv.Key) && Contains(kv.Key, container))
					stale++;

			return missing + stale;
		}

		static int IndexOf(List<TContainer> list, TContainer container)
		{
			for (var i = 0; i < list.Count; i++)
				if (ReferenceEquals(list[i], container))
					return i;

			return -1;
		}
	}
}
