#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// DEF-LANES P3b (design notes 03-05): a set of cells as an identity. The cells are kept in (Y, X) order, run-length encoded as rows
	/// of consecutive cells (Y, first X, count). The encoding is lossless, so two footprints are equal exactly when their runs are equal.
	/// The hash only picks the bucket: equality always compares every run, so a hash collision can cost time and never identity.
	/// Zone ids are never part of it (they are reassigned on a re-cut). Pure, immutable.
	/// </summary>
	public sealed class LaneFootprint : IEquatable<LaneFootprint>, IComparable<LaneFootprint>
	{
		public static readonly LaneFootprint Empty = new([], 0, null);

		// Y, first X, count; rows in (Y, X) order, never touching (two runs of one row are merged when adjacent).
		readonly int[] runs;
		readonly ulong hash;

		public int Count { get; }

		LaneFootprint(int[] runs, int count, Func<int[], ulong> hasher)
		{
			this.runs = runs;
			Count = count;
			hash = hasher != null ? hasher(runs) : Fnv(runs);
		}

		/// <summary>Any order, duplicates allowed. <paramref name="hasher"/> is for tests only (forcing a collision).</summary>
		public static LaneFootprint From(IEnumerable<CPos> cells, Func<int[], ulong> hasher = null)
		{
			var sorted = new List<CPos>(cells);
			if (sorted.Count == 0)
				return hasher == null ? Empty : new LaneFootprint([], 0, hasher);

			sorted.Sort(CompareCells);
			var runs = new List<int>();
			var count = 0;
			var last = sorted[0];
			var first = true;
			foreach (var cell in sorted)
			{
				if (!first && cell == last)
					continue;

				if (!first && cell.Y == last.Y && cell.X == last.X + 1)
					runs[^1]++;
				else
				{
					runs.Add(cell.Y);
					runs.Add(cell.X);
					runs.Add(1);
				}

				count++;
				last = cell;
				first = false;
			}

			return new LaneFootprint(runs.ToArray(), count, hasher);
		}

		public static int CompareCells(CPos a, CPos b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X);

		static ulong Fnv(int[] values)
		{
			var h = 14695981039346656037UL;
			foreach (var v in values)
			{
				h ^= (uint)v;
				h *= 1099511628211UL;
			}

			return h;
		}

		/// <summary>The smallest cell in (Y, X) order. Derived: for ordering and log text, never a key.</summary>
		public CPos Anchor => runs.Length == 0 ? CPos.Zero : new CPos(runs[1], runs[0]);

		/// <summary>The middle cell of the footprint in (Y, X) order: the point range tests measure to.</summary>
		public CPos Middle
		{
			get
			{
				var skip = Count / 2;
				for (var r = 0; r < runs.Length; r += 3)
				{
					if (skip < runs[r + 2])
						return new CPos(runs[r + 1] + skip, runs[r]);

					skip -= runs[r + 2];
				}

				return CPos.Zero;
			}
		}

		public IEnumerable<CPos> Cells()
		{
			for (var r = 0; r < runs.Length; r += 3)
				for (var i = 0; i < runs[r + 2]; i++)
					yield return new CPos(runs[r + 1] + i, runs[r]);
		}

		public bool Contains(CPos cell)
		{
			for (var r = 0; r < runs.Length; r += 3)
			{
				if (runs[r] > cell.Y)
					return false;

				if (runs[r] == cell.Y && cell.X >= runs[r + 1] && cell.X < runs[r + 1] + runs[r + 2])
					return true;
			}

			return false;
		}

		/// <summary>The number of cells both footprints hold (the re-map measure after a re-cut). Both run lists are sorted: one merge.</summary>
		public int Overlap(LaneFootprint other)
		{
			var shared = 0;
			var a = 0;
			var b = 0;
			while (a < runs.Length && b < other.runs.Length)
			{
				if (runs[a] != other.runs[b])
				{
					if (runs[a] < other.runs[b])
						a += 3;
					else
						b += 3;

					continue;
				}

				var aEnd = runs[a + 1] + runs[a + 2];
				var bEnd = other.runs[b + 1] + other.runs[b + 2];
				var common = Math.Min(aEnd, bEnd) - Math.Max(runs[a + 1], other.runs[b + 1]);
				if (common > 0)
					shared += common;

				if (aEnd <= bEnd)
					a += 3;
				else
					b += 3;
			}

			return shared;
		}

		public bool Equals(LaneFootprint other)
		{
			if (other is null || hash != other.hash || runs.Length != other.runs.Length)
				return false;

			for (var i = 0; i < runs.Length; i++)
				if (runs[i] != other.runs[i])
					return false;

			return true;
		}

		public override bool Equals(object obj) => Equals(obj as LaneFootprint);

		public override int GetHashCode() => (int)(hash ^ (hash >> 32));

		/// <summary>The key order of gates: by anchor, then run by run, then the shorter first. Total and independent of any id.</summary>
		public int CompareTo(LaneFootprint other)
		{
			if (other is null)
				return 1;

			var n = Math.Min(runs.Length, other.runs.Length);
			for (var i = 0; i < n; i++)
				if (runs[i] != other.runs[i])
					return runs[i].CompareTo(other.runs[i]);

			return runs.Length.CompareTo(other.runs.Length);
		}

		/// <summary>The save text: the runs, comma separated. <see cref="Decode"/> returns null for anything that is not exactly this.</summary>
		public string Encode()
		{
			var text = new StringBuilder();
			for (var i = 0; i < runs.Length; i++)
			{
				if (i > 0)
					text.Append(',');

				text.Append(runs[i].ToString(CultureInfo.InvariantCulture));
			}

			return text.ToString();
		}

		public static LaneFootprint Decode(string text)
		{
			if (string.IsNullOrEmpty(text))
				return null;

			var parts = text.Split(',');
			if (parts.Length % 3 != 0)
				return null;

			// Through From, so a text that is valid but not canonical (unsorted, overlapping or touching runs) still gives the one identity.
			var cells = new List<CPos>();
			for (var r = 0; r < parts.Length; r += 3)
			{
				if (!int.TryParse(parts[r], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
					|| !int.TryParse(parts[r + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
					|| !int.TryParse(parts[r + 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
					|| count <= 0 || count > 4096 || cells.Count + count > 65536)
					return null;

				for (var i = 0; i < count; i++)
					cells.Add(new CPos(x + i, y));
			}

			return From(cells);
		}

		public override string ToString() => $"{Anchor}x{Count}";
	}
}
