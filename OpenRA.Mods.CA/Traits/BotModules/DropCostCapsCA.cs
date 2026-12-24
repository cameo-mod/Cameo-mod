#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public sealed class DropProbeBudget
	{
		public const int Limit = 4;
		int tick = -1;
		int used;

		public bool Take(int now)
		{
			if (tick != now)
			{
				tick = now;
				used = 0;
			}

			if (used >= Limit)
				return false;
			used++;
			return true;
		}
	}

	// Each region indexes the closed discs intersecting its 8 x 8 square of cell centres.
	public sealed class DropAirIndex
	{
		public const int Limit = 64;
		readonly Dictionary<(int X, int Y), List<(CPos Cell, int Range)>> buckets = [];
		readonly List<(CPos Cell, int Range)> version = [];


		public void Prepare(List<(CPos Cell, int Range)> zones, int extent = 32768)
		{
			if (version.SequenceEqual(zones))
				return;
			version.Clear();
			version.AddRange(zones);
			buckets.Clear();
			foreach (var zone in zones)
			{
				var c = zone.Cell;
				var r = Math.Abs((long)zone.Range);
				// Signed cell coordinates can extend beyond projected width on isometric maps.
				var x0 = (int)Math.Max(-extent, c.X - r) >> 3;
				var x1 = (int)Math.Min(extent, c.X + r) >> 3;
				var y0 = (int)Math.Max(-extent, c.Y - r) >> 3;
				var y1 = (int)Math.Min(extent, c.Y + r) >> 3;
				for (var y = y0; y <= y1; y++)
					for (var x = x0; x <= x1; x++)
					{
						var dx = c.X - Math.Clamp(c.X, x * 8, x * 8 + 7);
						var dy = c.Y - Math.Clamp(c.Y, y * 8, y * 8 + 7);
						if ((long)dx * dx + (long)dy * dy > r * r)
							continue;
						if (!buckets.TryGetValue((x, y), out var list))
							buckets.Add((x, y), list = []);
						if (list.Count <= Limit)
							list.Add(zone);
					}
			}
		}

		public bool Threat(CPos cell)
		{
			if (!buckets.TryGetValue((cell.X >> 3, cell.Y >> 3), out var list))
				return false;
			if (list.Count > Limit)
				return true;
			foreach (var zone in list)
				if ((zone.Cell - cell).LengthSquared <= (long)zone.Range * zone.Range)
					return true;
			return false;
		}
	}

	public partial class SquadManagerBotModuleCA
	{
		static readonly ConditionalWeakTable<Player, DropProbeBudget> DropBudgets = new();
		readonly DropAirIndex dropAir = new();
		readonly Dictionary<(Locomotor Mover, CPos End), bool> landingMemo = [];
		readonly HashSet<Locomotor> landingWatched = [];
		ActorInfo landingType;
		CPos landingCell, landingTarget;
		bool landingPending, landingWake;
		int landingLastTick = -1;

		void LandingChanged(CPos cell, short oldCost, short newCost)
		{
			if ((oldCost == PathGraph.MovementCostForUnreachableCell) != (newCost == PathGraph.MovementCostForUnreachableCell))
				landingMemo.Clear();
		}

		void ForgetLanding()
		{
			foreach (var mover in landingWatched)
				mover.CellCostChanged -= LandingChanged;
			landingWatched.Clear();
			landingMemo.Clear();
			landingType = null;
			landingPending = landingWake = false;
		}

		bool LandingProbe(IPathFinder finder, Locomotor mover, CPos end)
		{
			if (landingMemo.TryGetValue((mover, end), out var value))
				return value;
			if (!DropBudgets.GetValue(Player, _ => new DropProbeBudget()).Take(World.WorldTick))
			{
				landingPending = landingWake = true;
				return false;
			}

#if CAMEO_DEV_LOGGING
			using var probe = SmartCost.Span("landing_probe");
#endif
			if (landingWatched.Add(mover))
				mover.CellCostChanged += LandingChanged;
			return landingMemo[(mover, end)] = finder.PathExistsForLocomotor(mover, landingCell, end);
		}

		// Only terrain answers cross ticks. The mission owner checks intel, standability,
		// objective and orders again at its next visit. No orders from the tick hook.
		void AdvanceLanding()
		{
			if (!landingPending || landingLastTick == World.WorldTick || dropLethal == null)
				return;
#if CAMEO_DEV_LOGGING
			using var visit = SmartCost.Visit(Player, "landing_resume");
#endif
			CheckLandingPaths(landingType, landingCell, landingTarget);
		}
	}
}
