#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 1: the world-free core of the team enemy memory. One table per enemy owner (an int key chosen by the board, the owner's place in the world's
	/// player list), each a record per actor id. The rules are the per-bot BotFogMemory rules, lifted out so they can be tested without a world and shared by a whole team:
	/// <list type="bullet">
	/// <item>A pass is <see cref="Begin"/>, any number of <see cref="Put"/>, then <see cref="End"/>. A record put as seen this pass is kept; a remembered record that was not seen is forgotten
	/// when its cell is in sight of ANY member (the caller's <c>cellVisible</c>) or, for a non-building, when it was last seen more than the timeout ago (BotFogMemory.ForgetUnseen).</item>
	/// <item>A record carries its first-seen tick across sightings; a forgotten id seen again starts fresh (<see cref="FirstSeenOf"/>).</item>
	/// <item>Determinism: records iterate in actor-id order (a sorted table), owners by their key, members by their index. Nothing is decided from hash order; the seen set is only looked up.</item>
	/// <item>The writer of a pass is the lowest living member (<see cref="WriterOf"/>); the table belongs to the board, not to the writer, so a hand-over loses nothing.</item>
	/// </list>
	/// The record type is generic (the Cameo assembly's ObservedActor is internal there); the four accessors say where a record is, whether it is a building, when it was last seen and when first.
	/// </summary>
	public sealed class TeamMemoryCore<TRecord>
		where TRecord : class
	{
		sealed class Table
		{
			public readonly SortedDictionary<uint, TRecord> Records = new();
			public readonly HashSet<uint> Seen = new();
			public int[] Views = Array.Empty<int>();
		}

		static readonly IReadOnlyCollection<TRecord> None = Array.Empty<TRecord>();

		readonly List<Table> tables = new();
		readonly List<uint> forgotten = new();

		// ESTIMATE_FROM_TEAM_01: what End dropped in the last timeout span, with the tick and whether the record's cell was in view (seen empty). A reader that replays a table after the pass asks here.
		readonly Dictionary<uint, (int Tick, bool InView)> gone = new();
		readonly Func<TRecord, CPos> cellOf;
		readonly Func<TRecord, bool> isBuilding;
		readonly Func<TRecord, int> lastSeenOf;
		readonly Func<TRecord, int> firstSeenOf;

		public TeamMemoryCore(Func<TRecord, CPos> cellOf, Func<TRecord, bool> isBuilding, Func<TRecord, int> lastSeenOf, Func<TRecord, int> firstSeenOf)
		{
			this.cellOf = cellOf;
			this.isBuilding = isBuilding;
			this.lastSeenOf = lastSeenOf;
			this.firstSeenOf = firstSeenOf;
		}

		/// <summary>World tick of the last completed pass; -1 before the first.</summary>
		public int Tick { get; private set; } = -1;

		/// <summary>Grows by one on every completed pass.</summary>
		public int Generation { get; private set; }

		/// <summary>The number of owner tables that exist (an owner key above the highest one ever used has none).</summary>
		public int OwnerCount => tables.Count;

		/// <summary>The lowest-index living member is the writer; -1 when nobody lives (the board is dropped). Members are given in their fixed index order.</summary>
		public static int WriterOf(IReadOnlyList<bool> alive)
		{
			for (var i = 0; i < alive.Count; i++)
				if (alive[i])
					return i;

			return -1;
		}

		Table Of(int owner)
		{
			while (tables.Count <= owner)
				tables.Add(new Table());

			return tables[owner];
		}

		/// <summary>Starts a pass: nothing is seen yet, no member has a live count.</summary>
		public void Begin()
		{
			foreach (var table in tables)
			{
				table.Seen.Clear();
				Array.Clear(table.Views, 0, table.Views.Length);
			}
		}

		/// <summary>True when the owner's table holds the id, whether seen this pass or remembered from before (the frozen walk skips such an id, as BotFogMemory does).</summary>
		public bool Contains(int owner, uint id) => owner >= 0 && owner < tables.Count && tables[owner].Records.ContainsKey(id);

		/// <summary>ESTIMATE_FROM_TEAM_01: the id was put as seen live in the last pass (false again once the next pass begins).</summary>
		public bool SeenNow(int owner, uint id) => owner >= 0 && owner < tables.Count && tables[owner].Seen.Contains(id);

		/// <summary>ESTIMATE_FROM_TEAM_01: the pass that dropped the id did so with its cell in view (seen empty). False for an id dropped by the timeout, moved to another table,
		/// seen again since, or dropped longer ago than one timeout.</summary>
		public bool ForgottenInView(uint id) => gone.TryGetValue(id, out var note) && note.InView;

		/// <summary>The first-seen tick of a record about to replace the owner's record of <paramref name="id"/>: kept when the id is in the table, <paramref name="tick"/> when it is new or was forgotten.</summary>
		public int FirstSeenOf(int owner, uint id, int tick) =>
			owner >= 0 && owner < tables.Count && tables[owner].Records.TryGetValue(id, out var old) ? firstSeenOf(old) : tick;

		/// <summary>Stores the record of one sighting. <paramref name="seenNow"/> = seen live this pass (never forgotten by this pass); false = taken from a frozen layer (the forget rule may drop it).</summary>
		public void Put(int owner, uint id, TRecord record, bool seenNow)
		{
			var table = Of(owner);
			if (gone.Count > 0)
				gone.Remove(id);

			if (!table.Records.ContainsKey(id))
			{
				// N2 (owner change): an id new to this owner is no longer another owner's. A capture drops the old owner's record at once. A remembered (frozen) sighting never displaces
				// a record another owner's table got from a live sighting this pass: a stale frozen owner must not undo what is in view.
				for (var other = 0; other < tables.Count; other++)
				{
					if (other == owner || !tables[other].Records.ContainsKey(id))
						continue;

					if (!seenNow && tables[other].Seen.Contains(id))
						return;

					tables[other].Records.Remove(id);
				}
			}

			table.Records[id] = record;
			if (seenNow)
				table.Seen.Add(id);
		}

		/// <summary>The table was changed after a pass ended (a top-up): the generation grows so a cached view is invalidated.</summary>
		public void Touch() => Generation++;

		/// <summary>Counts one live sighting of a flagged record (a harvester) as viewed by <paramref name="member"/> this pass.</summary>
		public void AddView(int owner, int member)
		{
			var table = Of(owner);
			if (table.Views.Length <= member)
				Array.Resize(ref table.Views, member + 1);

			table.Views[member]++;
		}

		/// <summary>The live sightings counted for the member in the last pass (0 for an unknown owner or member).</summary>
		public int Views(int owner, int member) =>
			owner >= 0 && owner < tables.Count && member >= 0 && member < tables[owner].Views.Length ? tables[owner].Views[member] : 0;

		/// <summary>Ends the pass: forgets, publishes the tick and grows the generation. <paramref name="cellVisible"/> is true when any member sees the cell now.</summary>
		public void End(int tick, Func<CPos, bool> cellVisible, int timeoutTicks)
		{
			PruneGone(tick, timeoutTicks);
			foreach (var table in tables)
			{
				forgotten.Clear();
				foreach (var pair in table.Records)
				{
					if (table.Seen.Contains(pair.Key))
						continue;

					var record = pair.Value;
					var inView = cellVisible(cellOf(record));
					if (inView || (!isBuilding(record) && tick - lastSeenOf(record) > timeoutTicks))
					{
						forgotten.Add(pair.Key);
						gone[pair.Key] = (tick, inView);
					}
				}

				foreach (var id in forgotten)
					table.Records.Remove(id);
			}

			Tick = tick;
			Generation++;
		}

		// Notes older than one timeout leave: every living reader replays far more often than that.
		void PruneGone(int tick, int timeoutTicks)
		{
			if (gone.Count == 0)
				return;

			forgotten.Clear();
			foreach (var pair in gone)
				if (tick - pair.Value.Tick > timeoutTicks)
					forgotten.Add(pair.Key);

			foreach (var id in forgotten)
				gone.Remove(id);
		}

		/// <summary>The owner's records in actor-id order; empty for an owner nothing was ever put for. Live: it changes at the next pass, never during a read made in one bot tick.</summary>
		public IReadOnlyCollection<TRecord> Remembered(int owner) =>
			owner >= 0 && owner < tables.Count ? tables[owner].Records.Values : None;

		/// <summary>The record of an actor id over every owner table, in owner-key order (an id sits in one table: <see cref="Put"/> removes it from the others).</summary>
		public bool TryGet(uint id, out TRecord record)
		{
			foreach (var table in tables)
				if (table.Records.TryGetValue(id, out record))
					return true;

			record = null;
			return false;
		}

		/// <summary>Drops every record (the team is gone). The generation still grows, so a cached view is invalidated.</summary>
		public void Clear()
		{
			foreach (var table in tables)
			{
				table.Records.Clear();
				table.Seen.Clear();
				Array.Clear(table.Views, 0, table.Views.Length);
			}

			gone.Clear();
			Generation++;
		}
	}
}
