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
	// HARV-VALUE-02 income edge (USER 12-14 "always push a bit more toward harvesters, slightly more income than the enemy"; sizing
	// HARV_VALUE_02_INCOME_EDGE_SIZING_01 6b02081d; Orchestrator rulings Q1-Q4 and spawner ruling A; USER 12-18 miner rule; row harv_income_edge_01).
	// Normal factions, in harvesters: target = margin x max(own base target, observed enemy harvester value / own value per harvester), capped by the count
	// path's refinery capacity (the cap), never below the base target. Spawner factions, in MINERS (a miner is a refinery and its harvesters in one unit):
	// target = min(field bound, ceil(margin x max(planned miners, observed enemy harvester value / value per miner))); the field bound = own standing spawner
	// refineries + the free fields (seen, reachable, held by no refinery or miner of anyone). The margin is the learned knob (prior 1200 per mille, floor 1000 =
	// never below parity). The enemy value is fog-honest (remembered sightings only); nothing observed = 0. Integers only, no division inside a comparison.
	public static partial class AblationIds
	{
		public const string HarvIncomeEdge01 = "harv_income_edge_01";
	}

	public static class HarvIncomeEdgeCA
	{
		public const string MarginKnob = "harv.income_edge_margin_permille";
		public const int MinMargin = 1000;
		public const int MaxMargin = 3000;

		public readonly record struct Edge(int Want, int Final, int Excess, bool FieldBoundHit);

		static long CeilDiv(long a, long b) => b <= 0 || a <= 0 ? 0 : (a + b - 1) / b;

		static int Clamp(long v) => (int)Math.Clamp(v, 0, int.MaxValue);

		/// <summary>The mean observed harvester value per enemy, over the enemies with any sighting (an unscouted enemy reads 0 under fog and would
		/// understate the rest); rounded half up. None observed = 0.</summary>
		public static long EnemyValue(IEnumerable<long> perEnemy)
		{
			long sum = 0;
			var n = 0;
			foreach (var v in perEnemy)
				if (v > 0)
				{
					sum += v;
					n++;
				}

			return n == 0 ? 0 : (2 * sum + n) / (2 * n);
		}

		/// <summary>Normal factions: the harvester target with the edge. <paramref name="capCount"/> is the refinery capacity of the count path (its cap);
		/// the result never drops below <paramref name="baseTarget"/>. The part above the cap is reported as excess (DEV row only, ruling Q3).</summary>
		public static Edge Harvesters(int baseTarget, int capCount, long enemyValue, long valuePerHarvester, int marginPermille)
		{
			if (baseTarget <= 0)
				return new Edge(0, Math.Max(0, baseTarget), 0, false);

			var m = Math.Clamp(marginPermille, MinMargin, MaxMargin);
			var enemyUnits = CeilDiv(enemyValue, valuePerHarvester);
			var want = CeilDiv(m * Math.Max(baseTarget, enemyUnits), 1000);
			var final = Math.Max(baseTarget, Math.Min(want, Math.Max(0, capCount)));
			return new Edge(Clamp(want), Clamp(final), Clamp(want - final), false);
		}

		/// <summary>Spawner factions (USER 12-18), in miners: min(field bound, ceil(margin x max(planned, enemy value / value per miner))).</summary>
		public static Edge Miners(int plannedMiners, int fieldBound, long enemyValue, long valuePerMiner, int marginPermille)
		{
			var m = Math.Clamp(marginPermille, MinMargin, MaxMargin);
			var enemyMiners = CeilDiv(enemyValue, valuePerMiner);
			var want = CeilDiv(m * Math.Max(Math.Max(0, plannedMiners), enemyMiners), 1000);
			var bound = Math.Max(0, fieldBound);
			var final = Math.Min(want, bound);
			return new Edge(Clamp(want), Clamp(final), Clamp(want - final), want > bound);
		}

		/// <summary>The field bound of a spawner economy: the fields its own standing miners hold plus the free fields.</summary>
		public static int FieldBound(int ownSpawnerRefineries, int freeFields) => Math.Max(0, ownSpawnerRefineries) + Math.Max(0, freeFields);

		/// <summary>The player is a spawner economy now: it owns a refinery and every own standing refinery is spawning (a TKM refinery before its plug,
		/// or a captured plain refinery, keeps the player on the harvester path, where the edge works in bought harvesters).</summary>
		public static bool SpawnerEconomy(int ownRefineries, int spawningRefineries) => ownRefineries > 0 && spawningRefineries >= ownRefineries;

		/// <summary>One more miner is wanted: the own miners (standing, mobile, queued) are below the edge's final miner target.</summary>
		public static bool MinerWanted(int ownMiners, Edge edge) => Math.Max(0, ownMiners) < edge.Final;

		/// <summary>A resource field: its cells, the cell nearest its centre (seen and path checks) and its bounding box.</summary>
		public readonly record struct Field(CPos[] Cells, CPos Center, int MinX, int MinY, int MaxX, int MaxY);

		/// <summary>The field of a non-empty cell group: the centre is the cell with the least squared distance to the mean (integers: n x cell - sum),
		/// ties to the first cell in the group's order.</summary>
		public static Field Describe(CPos[] cells)
		{
			long sx = 0, sy = 0;
			int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
			foreach (var c in cells)
			{
				sx += c.X;
				sy += c.Y;
				minX = Math.Min(minX, c.X);
				minY = Math.Min(minY, c.Y);
				maxX = Math.Max(maxX, c.X);
				maxY = Math.Max(maxY, c.Y);
			}

			var n = (long)cells.Length;
			var center = cells[0];
			var best = long.MaxValue;
			foreach (var c in cells)
			{
				var dx = n * c.X - sx;
				var dy = n * c.Y - sy;
				var d = dx * dx + dy * dy;
				if (d < best)
				{
					best = d;
					center = c;
				}
			}

			return new Field(cells, center, minX, minY, maxX, maxY);
		}

		/// <summary>A refinery (own, allied, or a remembered enemy one) holds a field when it stands inside the field's box grown by
		/// <paramref name="radius"/> cells (a refinery docks beside its field, not on it).</summary>
		public static bool Held(Field field, CPos refinery, int radius) =>
			refinery.X >= field.MinX - radius && refinery.X <= field.MaxX + radius && refinery.Y >= field.MinY - radius && refinery.Y <= field.MaxY + radius;

		/// <summary>A field a new miner may take: seen (explored), reachable by the miner, and held by no refinery or miner of anyone (own, ally, remembered enemy).</summary>
		public static bool FieldFree(bool explored, bool reachable, bool held) => explored && reachable && !held;

		/// <summary>The resource cells grouped into 8-connected fields (done once at load). Deterministic: cells by X then Y, fields by their first cell.</summary>
		public static List<CPos[]> GroupFields(IEnumerable<CPos> cells)
		{
			var open = new HashSet<CPos>(cells);
			var ordered = new List<CPos>(open);
			ordered.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
			var fields = new List<CPos[]>();
			var stack = new Stack<CPos>();
			foreach (var start in ordered)
			{
				if (!open.Remove(start))
					continue;

				var field = new List<CPos> { start };
				stack.Push(start);
				while (stack.Count > 0)
				{
					var c = stack.Pop();
					for (var dx = -1; dx <= 1; dx++)
						for (var dy = -1; dy <= 1; dy++)
						{
							var n = new CPos(c.X + dx, c.Y + dy);
							if ((dx != 0 || dy != 0) && open.Remove(n))
							{
								field.Add(n);
								stack.Push(n);
							}
						}
				}

				field.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
				fields.Add(field.ToArray());
			}

			return fields;
		}
	}
}
