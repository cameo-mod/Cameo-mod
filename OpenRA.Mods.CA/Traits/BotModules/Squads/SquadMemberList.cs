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
using System.Collections;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// UBA-SQUAD-01 S2: a unit list (a squad's members or the idle pool) whose every write also goes to the manager's
	/// <see cref="SquadMembershipBook{TKey,TContainer}"/>. It has the members of List&lt;T&gt; that the squad code uses, with
	/// the same order, results and predicate call pattern, so the call sites are unchanged and the lists behave exactly
	/// as before. The book is a shadow: it is told, never asked, so nothing here can change a decision.
	/// An item whose key is null (a wrapper without an actor) is kept in the list and not recorded.
	/// </summary>
	public class SquadMemberList<T, TKey> : IList<T>, IReadOnlyList<T>, ISquadMemberContainer<TKey>
		where TKey : class
	{
		readonly List<T> items = new();
		readonly Func<T, TKey> keyOf;
		readonly Predicate<T> removeAllThunk;
		SquadMembershipBook<TKey, ISquadMemberContainer<TKey>> book;
		Predicate<T> removeAllMatch;
		List<TKey> removeAllKeys;
		List<TKey> removedKeysScratch;

		// M2-e S3: keys whose unit a refused lease claim asks this list to drop. Removed at the end of the list write, never inside Note.
		readonly List<TKey> pendingRemovals = new();

		// True while the list is outside the manager's squad list (a new squad not entered yet, a dissolved one): nothing is recorded then.
		bool forgotten = true;

		public SquadMemberList(Func<T, TKey> keyOf)
		{
			this.keyOf = keyOf;
			removeAllThunk = RemoveAllStep;
		}

		/// <summary>Names the book. Recording starts with <see cref="Record"/> (the squad enters the squad list), not here.</summary>
		public void Bind(SquadMembershipBook<TKey, ISquadMemberContainer<TKey>> to)
		{
			if (ReferenceEquals(book, to))
				return;

			Forget();
			book = to;
		}

		/// <summary>The list entered the manager's squad list: every held item is recorded and later writes are too. No effect while already recording.</summary>
		public void Record()
		{
			if (!forgotten)
				return;

			forgotten = false;
			if (book == null)
				return;

			foreach (var item in items)
				Note(item);

			FlushRemovals();
		}

		/// <summary>
		/// The list left the manager's squad list, possibly with items still in it (a dissolved squad): the book drops them, the
		/// list keeps them. Writes made while forgotten are not recorded, so the book holds no reference to a squad that is gone.
		/// </summary>
		public void Forget()
		{
			if (forgotten)
				return;

			DropAll();
			forgotten = true;
		}

		// Cost follows this list's size, not the book's.
		void DropAll()
		{
			if (book == null)
				return;

			foreach (var item in items)
			{
				var key = keyOf(item);
				if (key != null)
					book.Remove(key, this);
			}
		}

		SquadMembershipBook<TKey, ISquadMemberContainer<TKey>> Live => forgotten ? null : book;

		void Note(T item)
		{
			var key = keyOf(item);
			if (key != null)
				Live?.Add(key, this);
		}

		void Unnote(T item)
		{
			var key = keyOf(item);
			if (key != null && Live != null && !ContainsKey(key))
				book.Remove(key, this);
		}

		// A list may hold one unit twice; the book holds it once, so it is dropped only when the last entry left.
		bool ContainsKey(TKey key)
		{
			foreach (var item in items)
				if (EqualityComparer<TKey>.Default.Equals(keyOf(item), key))
					return true;

			return false;
		}

		public int Count => items.Count;
		bool ICollection<T>.IsReadOnly => false;

		public T this[int index]
		{
			get => items[index];
			set
			{
				var old = items[index];
				items[index] = value;
				Unnote(old);
				Note(value);
				FlushRemovals();
			}
		}

		public void Add(T item)
		{
			items.Add(item);
			Note(item);
			FlushRemovals();
		}

		public void AddRange(IEnumerable<T> collection)
		{
			var start = items.Count;
			items.AddRange(collection);
			if (Live == null)
				return;

			for (var i = start; i < items.Count; i++)
				Note(items[i]);

			FlushRemovals();
		}

		public void Insert(int index, T item)
		{
			items.Insert(index, item);
			Note(item);
			FlushRemovals();
		}

		/// <summary>
		/// M2-e S3: a refused lease claim (the squad door) asks this list to drop the unit. The unit leaves at the end of the list write
		/// that recorded it (FlushRemovals), never inside Note, so the write that caused the refusal is complete first. Only this list is
		/// asked: a unit held by another list keeps its place there.
		/// </summary>
		public void DeferRemoval(TKey key) => pendingRemovals.Add(key);

		// Removes the first entry of each pending key, then tells the book, as a plain Remove does. A nested call (none today) returns at once;
		// the outer loop takes every pending key, popping from the end, so nothing is scanned twice. After the loop, each removed unit that no
		// container holds any more is reported to the book (RemovedByRefusal), outside Note. A Double is not reported: another container holds it.
		bool flushing;

		void FlushRemovals()
		{
			if (flushing || pendingRemovals.Count == 0)
				return;

			var removed = new List<TKey>();
			flushing = true;
			try
			{
				while (pendingRemovals.Count > 0)
				{
					var key = pendingRemovals[pendingRemovals.Count - 1];
					pendingRemovals.RemoveAt(pendingRemovals.Count - 1);
					for (var i = 0; i < items.Count; i++)
					{
						if (!EqualityComparer<TKey>.Default.Equals(keyOf(items[i]), key))
							continue;

						var old = items[i];
						items.RemoveAt(i);
						Unnote(old);
						removed.Add(key);
						break;
					}
				}
			}
			finally
			{
				flushing = false;
			}

			foreach (var key in removed)
				if (Live != null && Live.ContainerCount(key) == 0)
					Live.RemovedByRefusal(key);
		}

		public bool Remove(T item)
		{
			if (!items.Remove(item))
				return false;

			Unnote(item);
			return true;
		}

		public void RemoveAt(int index)
		{
			var old = items[index];
			items.RemoveAt(index);
			Unnote(old);
		}

		/// <summary>
		/// List&lt;T&gt;.RemoveAll with the same single predicate call per item, in order. The book is told after the list is
		/// compact again, and only for a key with no entry left: a unit held twice of which one entry survives stays recorded.
		/// No allocation in the usual case: the thunk and the key buffer are cached.
		/// </summary>
		public int RemoveAll(Predicate<T> match)
		{
			if (Live == null)
				return items.RemoveAll(match);

			// A predicate may run another RemoveAll on this list: keep the outer call's state (a nested call gets its own buffer).
			var outerMatch = removeAllMatch;
			var outerKeys = removeAllKeys;
			var keys = outerMatch == null ? removedKeysScratch ??= new List<TKey>() : new List<TKey>();
			keys.Clear();
			removeAllMatch = match;
			removeAllKeys = keys;
			try
			{
				return items.RemoveAll(removeAllThunk);
			}
			finally
			{
				removeAllMatch = outerMatch;
				removeAllKeys = outerKeys;

				// Also after a throwing predicate: each noted key is checked against what the list holds then.
				foreach (var key in keys)
					if (!ContainsKey(key))
						book?.Remove(key, this);

				keys.Clear();
			}
		}

		// Runs while the inner list is half compacted, so it only notes the key; the book is told in RemoveAll.
		bool RemoveAllStep(T item)
		{
			if (!removeAllMatch(item))
				return false;

			var key = keyOf(item);
			if (key != null)
				removeAllKeys.Add(key);

			return true;
		}

		public void Clear()
		{
			if (!forgotten)
				DropAll();

			items.Clear();
		}

		public bool Contains(T item) => items.Contains(item);
		public int IndexOf(T item) => items.IndexOf(item);
		public void CopyTo(T[] array, int arrayIndex) => items.CopyTo(array, arrayIndex);
		public List<TOutput> ConvertAll<TOutput>(Converter<T, TOutput> converter) => items.ConvertAll(converter);
		public bool Exists(Predicate<T> match) => items.Exists(match);
		public T Find(Predicate<T> match) => items.Find(match);
		public int FindIndex(Predicate<T> match) => items.FindIndex(match);
		public void ForEach(Action<T> action) => items.ForEach(action);

		/// <summary>The struct enumerator of the inner list, so a foreach allocates nothing (as on List&lt;T&gt;).</summary>
		public List<T>.Enumerator GetEnumerator() => items.GetEnumerator();
		IEnumerator<T> IEnumerable<T>.GetEnumerator() => items.GetEnumerator();
		IEnumerator IEnumerable.GetEnumerator() => items.GetEnumerator();

		/// <summary>The keys held now, for <see cref="SquadMembershipBook{TKey,TContainer}.Mismatches"/> (diagnostics only: it allocates).</summary>
		public IEnumerable<TKey> Keys()
		{
			foreach (var item in items)
			{
				var key = keyOf(item);
				if (key != null)
					yield return key;
			}
		}
	}
}
