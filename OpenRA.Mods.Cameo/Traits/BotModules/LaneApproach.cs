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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// DEF-LANES P3b step 3, the pure parts: the approach walk for a gate with no legal cell in reach (note 02 section 3.3 step 2), the gate an
	/// attack came through (note 01: the gate on the shortest zone route from the attacker's zone into the base zone), the split of the lane
	/// budget over the gates (note 03 section 3.2), and the save text of the floor/coverage alternation. No world: the map is read through
	/// the delegates the caller passes.
	/// </summary>
	public static class LaneApproach
	{
		/// <summary>Safety bounds of one walk (note 03 section 3.5), not behaviour knobs.</summary>
		public const int MaxHops = 16, MaxCells = 64;

		/// <summary>Cells between two points of the walk: the surroundings of two points (three cells wide) then touch without a gap worth a
		/// defence, and the first point lies INSIDE the reach the first search already covered, so the walk continues it toward the base.</summary>
		public const int StepCells = 2;

		// The point itself, then its eight neighbours: a fixed order, so the first legal cell does not depend on anything but the map.
		static readonly CVec[] Around =
		[
			new(0, 0), new(0, -1), new(1, 0), new(0, 1), new(-1, 0), new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)
		];

		/// <summary>
		/// From the gate toward the base in steps of <paramref name="step"/> cells: the first point whose surroundings hold a cell that lies on
		/// the defended side (<paramref name="inZone"/>), within <paramref name="maxRange"/> cells of the gate (a defence farther away would
		/// not cover it) and that <paramref name="canPlace"/> accepts. Null = none within the bounds.
		/// </summary>
		public static CPos? Walk(CPos gate, CPos home, int step, int maxRange, Func<CPos, bool> inZone, Func<CPos, bool> canPlace, out int tested)
		{
			tested = 0;
			var dx = home.X - gate.X;
			var dy = home.Y - gate.Y;
			var length = Math.Max(Math.Abs(dx), Math.Abs(dy));
			step = Math.Max(1, step);
			var reach = (long)maxRange * maxRange;
			for (var hop = 1; hop <= MaxHops; hop++)
			{
				var at = hop * step;
				if (at > length)
					break;

				var point = new CPos(gate.X + dx * at / length, gate.Y + dy * at / length);

				// Every later point is farther from the gate: nothing beyond the range can cover it.
				if ((point - gate).LengthSquared > reach)
					break;

				foreach (var d in Around)
				{
					var cell = point + d;
					if ((cell - gate).LengthSquared > reach || !inZone(cell))
						continue;

					if (++tested > MaxCells)
						return null;

					if (canPlace(cell))
						return cell;
				}
			}

			return null;
		}

		/// <summary>
		/// The gate by which the shortest zone route from <paramref name="fromZone"/> enters <paramref name="baseZone"/>
		/// (<paramref name="routes"/> = the travel table from the base zone), or -1: not done, unreached, already inside, or more than
		/// <see cref="MaxHops"/> zones away.
		/// </summary>
		public static int EntryGate(LaneRoutes routes, int fromZone, int baseZone)
		{
			if (routes == null || !routes.Done || fromZone < 0 || baseZone < 0 || fromZone == baseZone)
				return -1;

			var zone = fromZone;
			for (var hop = 0; hop < MaxHops && zone >= 0; hop++)
			{
				var next = routes.NextToward(zone);
				if (next == baseZone)
					return routes.GateToward(zone);

				zone = next;
			}

			return -1;
		}

		/// <summary>The lane budget in value: the extra share (per mille) of the bot's standing ground defence value, at least one basic defence.</summary>
		public static long Budget(long standingValue, long basicValue, int extraPermille)
		{
			return Math.Max(standingValue, basicValue) * Math.Max(0, extraPermille) / 1000;
		}

		/// <summary>One gate's part of the lane budget: by its share of the lane weight. No weight = nothing.</summary>
		public static long Split(long budget, int weight, int totalWeight)
		{
			return budget <= 0 || weight <= 0 || totalWeight <= 0 ? 0 : budget * weight / totalWeight;
		}
	}

	/// <summary>The save text of the gate alternation: whose turn is next while a floor is open, and the value of one basic defence.</summary>
	public static class LaneGateSave
	{
		public const string Key = "DefLaneGates";
		const int Version = 1;

		public static string Encode(bool coverageIsNext, long basicValue)
		{
			return Version + "," + (coverageIsNext ? 1 : 0) + "," + Math.Max(0, basicValue);
		}

		/// <summary>False = a damaged or other-version text: nothing is restored.</summary>
		public static bool Decode(string text, out bool coverageIsNext, out long basicValue)
		{
			coverageIsNext = false;
			basicValue = 0;
			var parts = (text ?? "").Split(',');
			if (parts.Length != 3 || !int.TryParse(parts[0], out var version) || version != Version)
				return false;

			if (!int.TryParse(parts[1], out var next) || (next != 0 && next != 1) || !long.TryParse(parts[2], out var basic) || basic < 0)
				return false;

			coverageIsNext = next == 1;
			basicValue = basic;
			return true;
		}
	}
}
