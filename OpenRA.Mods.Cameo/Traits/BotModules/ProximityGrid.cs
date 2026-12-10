#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// PERF-EXP-ENG-01 (item 1): a bucket grid over a fixed point set, so the planner's per-field reads (nearest own building, guard value within a radius,
	/// refinery within the claim radius) cost the points near the field instead of every point. Pure: no engine state, built once per replan.
	/// Equivalence contract (pinned by ProximityGridTest against the plain scans): NearestLength returns exactly min over points of (point - from).Length
	/// (CVec.Length is ISqrt of the squared length, monotone, so the point with the smallest squared distance also has the smallest Length);
	/// SumWithin returns exactly the sum of the values whose squared distance is at most the radius squared; AnyWithin is the matching existence test.
	/// </summary>
	public sealed class ProximityGrid
	{
		public const int BucketCells = 8;

		readonly CPos[] cells;
		readonly int[] values;
		readonly Dictionary<long, List<int>> buckets = new();
		readonly int minBx;
		readonly int maxBx;
		readonly int minBy;
		readonly int maxBy;

		public ProximityGrid(IReadOnlyList<CPos> points, IReadOnlyList<int> pointValues = null)
		{
			cells = new CPos[points.Count];
			values = pointValues == null ? null : new int[points.Count];
			minBx = int.MaxValue;
			minBy = int.MaxValue;
			maxBx = int.MinValue;
			maxBy = int.MinValue;
			for (var i = 0; i < points.Count; i++)
			{
				var p = points[i];
				cells[i] = p;
				if (values != null)
					values[i] = pointValues[i];

				var bx = Bucket(p.X);
				var by = Bucket(p.Y);
				minBx = Math.Min(minBx, bx);
				maxBx = Math.Max(maxBx, bx);
				minBy = Math.Min(minBy, by);
				maxBy = Math.Max(maxBy, by);
				var key = Key(bx, by);
				if (!buckets.TryGetValue(key, out var list))
					buckets[key] = list = new List<int>(4);

				list.Add(i);
			}
		}

		public int Count => cells.Length;

		static int Bucket(int coordinate) => coordinate >= 0 ? coordinate / BucketCells : -((-coordinate + BucketCells - 1) / BucketCells);

		static long Key(int bx, int by) => ((long)bx << 32) ^ (uint)by;

		/// <summary>The smallest (point - from).Length over the set; false for an empty set (the plain Min() would throw).</summary>
		public bool TryNearestLength(CPos from, out int length)
		{
			length = 0;
			if (cells.Length == 0)
				return false;

			var fx = Bucket(from.X);
			var fy = Bucket(from.Y);
			var farthest = Math.Max(Math.Max(Math.Abs(fx - minBx), Math.Abs(fx - maxBx)), Math.Max(Math.Abs(fy - minBy), Math.Abs(fy - maxBy)));
			var best = int.MaxValue;
			var bestCell = default(CPos);
			for (var ring = 0; ring <= farthest; ring++)
			{
				// Every point in ring r+1 or beyond is at least r * BucketCells + 1 cells away, so once the best squared distance is within r * BucketCells it cannot improve.
				if (best != int.MaxValue)
				{
					var reach = (long)(ring - 1) * BucketCells;
					if (ring >= 1 && best <= reach * reach)
						break;
				}

				VisitRing(fx, fy, ring, i =>
				{
					var dx = cells[i].X - from.X;
					var dy = cells[i].Y - from.Y;
					var d = dx * dx + dy * dy;
					if (d < best)
					{
						best = d;
						bestCell = cells[i];
					}
				});
			}

			length = (bestCell - from).Length;
			return true;
		}

		/// <summary>The sum of the values of every point with (point - from).LengthSquared at most radiusSquared. Needs the value array.</summary>
		public int SumWithin(CPos from, int radiusSquared)
		{
			var total = 0;
			VisitWithin(from, radiusSquared, i =>
			{
				total += values[i];
				return true;
			});

			return total;
		}

		/// <summary>True when some point has (point - from).LengthSquared at most radiusSquared.</summary>
		public bool AnyWithin(CPos from, int radiusSquared)
		{
			var found = false;
			VisitWithin(from, radiusSquared, i =>
			{
				found = true;
				return false;
			});

			return found;
		}

		void VisitWithin(CPos from, int radiusSquared, Func<int, bool> visit)
		{
			if (cells.Length == 0 || radiusSquared < 0)
				return;

			var radius = (int)Math.Ceiling(Math.Sqrt(radiusSquared));
			var x0 = Math.Max(Bucket(from.X - radius), minBx);
			var x1 = Math.Min(Bucket(from.X + radius), maxBx);
			var y0 = Math.Max(Bucket(from.Y - radius), minBy);
			var y1 = Math.Min(Bucket(from.Y + radius), maxBy);
			for (var bx = x0; bx <= x1; bx++)
			{
				for (var by = y0; by <= y1; by++)
				{
					if (!buckets.TryGetValue(Key(bx, by), out var list))
						continue;

					foreach (var i in list)
					{
						var dx = cells[i].X - from.X;
						var dy = cells[i].Y - from.Y;
						if (dx * dx + dy * dy <= radiusSquared && !visit(i))
							return;
					}
				}
			}
		}

		void VisitRing(int cx, int cy, int ring, Action<int> visit)
		{
			if (ring == 0)
			{
				VisitBucket(cx, cy, visit);
				return;
			}

			for (var bx = cx - ring; bx <= cx + ring; bx++)
			{
				VisitBucket(bx, cy - ring, visit);
				VisitBucket(bx, cy + ring, visit);
			}

			for (var by = cy - ring + 1; by <= cy + ring - 1; by++)
			{
				VisitBucket(cx - ring, by, visit);
				VisitBucket(cx + ring, by, visit);
			}
		}

		void VisitBucket(int bx, int by, Action<int> visit)
		{
			if (bx < minBx || bx > maxBx || by < minBy || by > maxBy)
				return;

			if (!buckets.TryGetValue(Key(bx, by), out var list))
				return;

			foreach (var i in list)
				visit(i);
		}
	}
}
