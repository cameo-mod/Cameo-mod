#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TIB-STEP-OFF-01: the pure rules. No world access, no RNG. The numbers are budgets and an order-rate limit, not play values: how long a unit is watched before
	/// the step, how far the search looks, and how much of it runs in one tick.
	/// </summary>
	public static class TerrainStepOffCA
	{
		/// <summary>Ticks between the first terrain damage and the decision. A unit that only passes, or that heals at least as fast as it is hurt, is out by then.</summary>
		public const int WatchTicks = 10;

		/// <summary>After a step, or a search without a cell, the unit is left alone this long, so nothing can send it back and forth.</summary>
		public const int RestTicks = 250;

		/// <summary>Walking steps the search looks out to: at most 17 x 17 cells.</summary>
		public const int Steps = 8;

		/// <summary>Cells around every searched cell in which a visible enemy counts for the direction; the list reaches this plus the steps from the unit.</summary>
		public const int EnemyCells = 12;

		/// <summary>Units watched or resting at one time; past it a hurt unit is noted at a later damage tick.</summary>
		public const int MaxWatched = 64;

		public const int LookupsPerTick = 8;

		/// <summary>The ground really costs it health: the unit lives and has less than when the watch began.</summary>
		public static bool StillHurt(int healthThen, int healthNow) => healthNow > 0 && healthNow < healthThen;

		/// <summary>Squared cell distance to the nearest of these cells; int.MaxValue when there is none.</summary>
		public static int NearestSquared(CPos from, IReadOnlyList<CPos> cells)
		{
			var nearest = int.MaxValue;
			for (var i = 0; i < cells.Count; i++)
				nearest = Math.Min(nearest, (cells[i] - from).LengthSquared);

			return nearest;
		}

		/// <summary>The first good cell by walking steps from the unit's cell, over cells it can step to; null when there is none within the steps.</summary>
		public static CPos? FirstCell(CPos from, int steps, Func<CPos, CPos, bool> canStep, Func<CPos, bool> good)
		{
			var seen = new HashSet<CPos> { from };
			var ring = new List<CPos> { from };
			for (var step = 1; step <= steps && ring.Count > 0; step++)
			{
				var next = new List<CPos>();
				foreach (var cell in ring)
				{
					foreach (var direction in CVec.Directions)
					{
						var c = cell + direction;
						if (seen.Contains(c) || !canStep(cell, c))
							continue;

						if (good(c))
							return c;

						seen.Add(c);
						next.Add(c);
					}
				}

				ring = next;
			}

			return null;
		}
	}
}
