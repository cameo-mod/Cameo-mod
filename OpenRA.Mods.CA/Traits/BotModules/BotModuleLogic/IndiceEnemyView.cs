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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 5 (row bwm_harvester_counts): the enemy base and unit counts per resource-map indice, built from REMEMBERED enemy records (the team table, or the bot's own
	/// table when the board did not serve) instead of the engine's live <c>ResourceIndice.EnemyBaseCount/EnemyUnitCount</c> (a fog-blind <c>FindActorsInCircle</c>). Pure: the host feeds
	/// <see cref="Add"/> one record location at a time and refreshes the friendly counts from the engine indices (own and allied actors are always known, so that read is honest).
	///
	/// Two rules of the engine are kept exactly (addendum 01 + 02, engine pin f63eb0d6):
	/// - the own-indice test is RAW: <see cref="OwnEnemyPresent"/> = enemy base or enemy unit count above 0, no friendly subtraction;
	/// - the neighbour read sums (enemy - friendly) over the up to 8 neighbours with NO per-indice floor and floors ONCE at 0 on each sum (<see cref="Nearby"/>).
	/// The neighbour set is the engine's own: the public static <c>ResourceMapBotModule.GetNeighbourIndices</c> of the pin (column and row tested before the flat index is formed, so an edge indice never reads the
	/// other end of the next row). One owner of the set.
	/// </summary>
	public sealed class IndiceEnemyView
	{
		readonly int length;
		readonly int columns;
		readonly int rows;
		readonly int radiusSquared;
		readonly int bucketSize;
		readonly CPos[] centres;
		readonly Dictionary<long, List<int>> buckets = new();

		// The records themselves, bucketed on the same grid, for CountNear (the avoidance bins and the site-threat host): rebuilt by Reset/Add, lists kept between builds.
		readonly struct Rec
		{
			public readonly int X;
			public readonly int Y;
			public readonly bool IsBase;

			public Rec(int x, int y, bool isBase)
			{
				X = x;
				Y = y;
				IsBase = isBase;
			}
		}

		readonly Dictionary<long, List<Rec>> recordBuckets = new();
		readonly int[] enemyBase;
		readonly int[] enemyUnit;
		readonly int[] friendlyBase;
		readonly int[] friendlyUnit;

		/// <param name="centres">The indice centres, by indice number.</param>
		/// <param name="columns">The engine's indice column count (the neighbour index stride).</param>
		/// <param name="rows">The engine's indice row count.</param>
		/// <param name="scanRadiusCells">The engine's indice scan radius in cells (the circle a record must fall in).</param>
		public IndiceEnemyView(CPos[] centres, int columns, int rows, int scanRadiusCells)
		{
			this.centres = centres;
			length = centres.Length;
			this.columns = columns;
			this.rows = rows;
			var radius = Math.Max(1, scanRadiusCells);
			radiusSquared = radius * radius;
			bucketSize = radius;
			enemyBase = new int[length];
			enemyUnit = new int[length];
			friendlyBase = new int[length];
			friendlyUnit = new int[length];

			for (var i = 0; i < length; i++)
			{
				var key = Key(Floor(centres[i].X, bucketSize), Floor(centres[i].Y, bucketSize));
				if (!buckets.TryGetValue(key, out var list))
					buckets[key] = list = new List<int>(4);

				list.Add(i);
			}
		}

		public int Length => length;

		/// <summary>Clears the enemy counts for a new build (the buckets are static for the map).</summary>
		public void Reset()
		{
			Array.Clear(enemyBase, 0, length);
			Array.Clear(enemyUnit, 0, length);
			foreach (var list in recordBuckets.Values)
				list.Clear();
		}

		/// <summary>Counts one remembered enemy record in every indice whose scan circle holds its cell (a record lands in up to four indices).</summary>
		public void Add(CPos location, bool isBase)
		{
			var bx = Floor(location.X, bucketSize);
			var by = Floor(location.Y, bucketSize);
			var recordKey = Key(bx, by);
			if (!recordBuckets.TryGetValue(recordKey, out var recordList))
				recordBuckets[recordKey] = recordList = new List<Rec>(4);

			recordList.Add(new Rec(location.X, location.Y, isBase));
			for (var dx = -1; dx <= 1; dx++)
			{
				for (var dy = -1; dy <= 1; dy++)
				{
					if (!buckets.TryGetValue(Key(bx + dx, by + dy), out var list))
						continue;

					foreach (var i in list)
					{
						var ox = centres[i].X - location.X;
						var oy = centres[i].Y - location.Y;
						if (ox * ox + oy * oy > radiusSquared)
							continue;

						if (isBase)
							enemyBase[i]++;
						else
							enemyUnit[i]++;
					}
				}
			}
		}

		/// <summary>Sets one indice's friendly counts (the engine's own, read from its indice object: own and allied actors are always known).</summary>
		public void SetFriendly(int index, int friendlyBaseCount, int friendlyUnitCount)
		{
			friendlyBase[index] = friendlyBaseCount;
			friendlyUnit[index] = friendlyUnitCount;
		}

		/// <summary>The own-indice test, raw: any remembered enemy base or unit in this indice (no friendly subtraction), as the engine's <c>EnemyBaseCount > 0 || EnemyUnitCount > 0</c>.</summary>
		public bool OwnEnemyPresent(int index) => enemyBase[index] > 0 || enemyUnit[index] > 0;

		/// <summary>
		/// The engine's neighbourhood read on the remembered counts: per neighbour (enemy - friendly) summed with no per-indice floor, then one floor at 0 on each sum; also the neighbour count.
		/// </summary>
		public void Nearby(int index, out int neighbourCount, out int nearbyEnemyUnit, out int nearbyEnemyBase)
		{
			Span<int> neighbours = stackalloc int[8];
			neighbourCount = ResourceMapBotModule.GetNeighbourIndices(index, columns, rows, neighbours);
			var sumBase = 0;
			var sumUnit = 0;
			for (var n = 0; n < neighbourCount; n++)
			{
				var neighbour = neighbours[n];
				sumBase += enemyBase[neighbour] - friendlyBase[neighbour];
				sumUnit += enemyUnit[neighbour] - friendlyUnit[neighbour];
			}

			nearbyEnemyUnit = Math.Max(sumUnit, 0);
			nearbyEnemyBase = Math.Max(sumBase, 0);
		}

		/// <summary>The same read without the neighbour count (the harvester's tuple).</summary>
		public void Nearby(int index, out int nearbyEnemyUnit, out int nearbyEnemyBase) => Nearby(index, out _, out nearbyEnemyUnit, out nearbyEnemyBase);

		/// <summary>The five values of the P1-T site seam (<c>KnownSiteThreat</c>): the indice's own remembered unit and base counts (raw), the neighbour count and the two neighbourhood sums.</summary>
		public void Site(int index, out int ownUnit, out int ownBase, out int neighbourCount, out int nearbyUnit, out int nearbyBase)
		{
			ownUnit = enemyUnit[index];
			ownBase = enemyBase[index];
			Nearby(index, out neighbourCount, out nearbyUnit, out nearbyBase);
		}

		/// <summary>Remembered enemy base and unit counts inside the BOX of half-side <paramref name="halfSideCells"/> around <paramref name="centre"/> (the shape the engine's avoidance bins use).</summary>
		public void CountInBox(CPos centre, int halfSideCells, out int baseCount, out int unitCount)
		{
			baseCount = 0;
			unitCount = 0;
			var reach = (halfSideCells + bucketSize - 1) / bucketSize;
			var bx = Floor(centre.X, bucketSize);
			var by = Floor(centre.Y, bucketSize);
			for (var dx = -reach; dx <= reach; dx++)
			{
				for (var dy = -reach; dy <= reach; dy++)
				{
					if (!recordBuckets.TryGetValue(Key(bx + dx, by + dy), out var list))
						continue;

					foreach (var r in list)
					{
						if (Math.Abs(r.X - centre.X) > halfSideCells || Math.Abs(r.Y - centre.Y) > halfSideCells)
							continue;

						if (r.IsBase)
							baseCount++;
						else
							unitCount++;
					}
				}
			}
		}

		/// <summary>Remembered enemy base and unit counts within <paramref name="radiusCells"/> cells of <paramref name="centre"/> (a circle on cell distance), over the buckets the records were added to.</summary>
		public void CountNear(CPos centre, int radiusCells, out int baseCount, out int unitCount)
		{
			baseCount = 0;
			unitCount = 0;
			var reach = (radiusCells + bucketSize - 1) / bucketSize;
			var radiusSq = radiusCells * radiusCells;
			var bx = Floor(centre.X, bucketSize);
			var by = Floor(centre.Y, bucketSize);
			for (var dx = -reach; dx <= reach; dx++)
			{
				for (var dy = -reach; dy <= reach; dy++)
				{
					if (!recordBuckets.TryGetValue(Key(bx + dx, by + dy), out var list))
						continue;

					foreach (var r in list)
					{
						var ox = r.X - centre.X;
						var oy = r.Y - centre.Y;
						if (ox * ox + oy * oy > radiusSq)
							continue;

						if (r.IsBase)
							baseCount++;
						else
							unitCount++;
					}
				}
			}
		}

		/// <summary>The enemy counts of one indice (raw), for the DEV compare and a second caller.</summary>
		public void Raw(int index, out int baseCount, out int unitCount)
		{
			baseCount = enemyBase[index];
			unitCount = enemyUnit[index];
		}

		static int Floor(int value, int size) => value >= 0 ? value / size : -((-value + size - 1) / size);

		static long Key(int bx, int by) => ((long)bx << 32) ^ (uint)by;
	}
}
