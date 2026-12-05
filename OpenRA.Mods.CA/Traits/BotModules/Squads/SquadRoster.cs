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
	/// UBA-SQUAD-01 S2: the squad list of one manager. It behaves as the List&lt;T&gt; it replaces (same order, results and
	/// predicate call pattern) and tells each squad when it enters or leaves the list, so the membership book drops the
	/// members of a dissolved squad and holds no reference to it. It changes no decision.
	/// </summary>
	public sealed class SquadRoster<TSquad> : IList<TSquad>, IReadOnlyList<TSquad>
	{
		readonly List<TSquad> items = new();
		readonly Action<TSquad> entered;
		readonly Action<TSquad> left;
		readonly Predicate<TSquad> removeAllThunk;
		Predicate<TSquad> removeAllMatch;

		public SquadRoster(Action<TSquad> entered, Action<TSquad> left)
		{
			this.entered = entered;
			this.left = left;
			removeAllThunk = RemoveAllStep;
		}

		public int Count => items.Count;
		bool ICollection<TSquad>.IsReadOnly => false;

		public TSquad this[int index]
		{
			get => items[index];
			set
			{
				var old = items[index];
				items[index] = value;
				if (!items.Contains(old))
					left(old);

				entered(value);
			}
		}

		public void Add(TSquad squad)
		{
			items.Add(squad);
			entered(squad);
		}

		public void Insert(int index, TSquad squad)
		{
			items.Insert(index, squad);
			entered(squad);
		}

		public bool Remove(TSquad squad)
		{
			if (!items.Remove(squad))
				return false;

			if (!items.Contains(squad))
				left(squad);

			return true;
		}

		public void RemoveAt(int index)
		{
			var old = items[index];
			items.RemoveAt(index);
			if (!items.Contains(old))
				left(old);
		}

		/// <summary>List&lt;T&gt;.RemoveAll with the same single predicate call per squad, in order.</summary>
		public int RemoveAll(Predicate<TSquad> match)
		{
			var outer = removeAllMatch;
			removeAllMatch = match;
			try
			{
				return items.RemoveAll(removeAllThunk);
			}
			finally
			{
				removeAllMatch = outer;
			}
		}

		bool RemoveAllStep(TSquad squad)
		{
			if (!removeAllMatch(squad))
				return false;

			left(squad);
			return true;
		}

		public void Clear()
		{
			foreach (var squad in items)
				left(squad);

			items.Clear();
		}

		public bool Contains(TSquad squad) => items.Contains(squad);
		public int IndexOf(TSquad squad) => items.IndexOf(squad);
		public void CopyTo(TSquad[] array, int arrayIndex) => items.CopyTo(array, arrayIndex);
		public List<TOutput> ConvertAll<TOutput>(Converter<TSquad, TOutput> converter) => items.ConvertAll(converter);
		public bool Exists(Predicate<TSquad> match) => items.Exists(match);
		public TSquad Find(Predicate<TSquad> match) => items.Find(match);
		public int FindIndex(Predicate<TSquad> match) => items.FindIndex(match);

		/// <summary>The struct enumerator of the inner list, so a foreach allocates nothing (as on List&lt;T&gt;).</summary>
		public List<TSquad>.Enumerator GetEnumerator() => items.GetEnumerator();
		IEnumerator<TSquad> IEnumerable<TSquad>.GetEnumerator() => items.GetEnumerator();
		IEnumerator IEnumerable.GetEnumerator() => items.GetEnumerator();
	}
}
