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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PERF-BB-01 Lane A (row perf_bb_sweep_memo): a pure memo for the two placement scans the base builder repeats with identical inputs inside one sweep.
	/// (a) The own-building gap buffer is built once per (building list, gap): the list is one array per sweep, so the reference is the sweep's identity.
	/// (b) The advisor's legal-cell list is built once per (world tick, building list, actor type, near-base flag, producer, centre, gap) and handed out as a copy.
	/// The world does not change inside one bot tick (orders are queued, not run), so a repeat with the same key returns what a rebuild would return.
	/// Nothing here decides anything: a miss runs the caller's own builder, a hit returns that builder's earlier result.
	/// </summary>
	public sealed class PlacementSweepMemo
	{
		readonly struct LegalKey : IEquatable<LegalKey>
		{
			readonly object actorInfo, producer;
			readonly bool nearBase;
			readonly CPos center;
			readonly int gap;

			public LegalKey(object actorInfo, bool nearBase, object producer, CPos center, int gap)
			{
				this.actorInfo = actorInfo;
				this.nearBase = nearBase;
				this.producer = producer;
				this.center = center;
				this.gap = gap;
			}

			public bool Equals(LegalKey other) =>
				ReferenceEquals(actorInfo, other.actorInfo) && ReferenceEquals(producer, other.producer) && nearBase == other.nearBase && center == other.center && gap == other.gap;
		}

		readonly List<(int Gap, HashSet<CPos> Cells)> buffers = new();
		readonly List<(LegalKey Key, List<CPos> Cells)> legal = new();
		object bufferSweep;
		object legalSweep;
		int legalTick = -1;

		/// <summary>Builder runs (misses) and reuses (hits), for the test and the before/after numbers. Record only.</summary>
		public int BufferBuilds { get; private set; }
		public int BufferHits { get; private set; }
		public int LegalBuilds { get; private set; }
		public int LegalHits { get; private set; }

		/// <summary>The gap buffer of this sweep. The set is shared between callers of one sweep: read it, never change it.</summary>
		public HashSet<CPos> Buffer(object sweep, int gap, Func<HashSet<CPos>> build)
		{
			if (!ReferenceEquals(bufferSweep, sweep))
			{
				buffers.Clear();
				bufferSweep = sweep;
			}

			foreach (var (g, cells) in buffers)
			{
				if (g == gap)
				{
					BufferHits++;
					return cells;
				}
			}

			var built = build();
			buffers.Add((gap, built));
			BufferBuilds++;
			return built;
		}

		/// <summary>The legal cells for this key in this tick. Every caller gets its own list (a copy), in the builder's order.</summary>
		public List<CPos> Legal(int tick, object sweep, object actorInfo, bool nearBase, object producer, CPos center, int gap, Func<List<CPos>> build)
		{
			if (tick != legalTick || !ReferenceEquals(legalSweep, sweep))
			{
				legal.Clear();
				legalTick = tick;
				legalSweep = sweep;
			}

			var key = new LegalKey(actorInfo, nearBase, producer, center, gap);
			foreach (var (k, cells) in legal)
			{
				if (k.Equals(key))
				{
					LegalHits++;
					return new List<CPos>(cells);
				}
			}

			var built = build();
			legal.Add((key, built));
			LegalBuilds++;
			return new List<CPos>(built);
		}
	}
}
