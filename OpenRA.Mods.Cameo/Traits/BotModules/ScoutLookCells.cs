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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// OBSERVATION-GAP P0 D2(e) look-unit cell gates (row scout_look_unit; DELTA_03 0cb456df N1 option (b); R_OBS_GAP_01 47cb4f3a C1). A look that ended "gone" (the
	/// unit died or left the bot's control) or "aborted" (it stopped short of the cell) cools its cell for LookCellCooloffTicks, so the next scan does not send the
	/// next pool unit to the same cell. A published cell is offered only when it is unseen, not cooling, not dangerous for the borrowed unit (the remembered ground
	/// threat the scout pick reads is at least the unit's cost) and reachable for the unit's locomotor. World-free, for the tests.
	/// </summary>
	public sealed class ScoutLookCells
	{
		readonly Dictionary<CPos, int> due = new();
		readonly List<CPos> expired = new();

		public int Count => due.Count;

		/// <summary>The end reasons that cool the look cell: the unit was lost there, or it stopped without reaching sight of it.</summary>
		public static bool Remembers(string reason) => reason == "gone" || reason == "aborted";

		/// <summary>The danger gate: a remembered threat at the cell's region at least the borrowed unit's cost (a cheap single look does not walk into it).</summary>
		public static bool Dangerous(int threat, int unitCost) => threat > 0 && threat >= Math.Max(1, unitCost);

		/// <summary>The cell cools until its window ends (strictly: cooling while tick &lt; end).</summary>
		public bool IsCooling(CPos cell, int tick) => due.TryGetValue(cell, out var end) && tick < end;

		/// <summary>Cool <paramref name="cell"/> for <paramref name="ticks"/> (at least 1); ended windows are dropped first, so the table holds only live windows.</summary>
		public void Note(CPos cell, int tick, int ticks)
		{
			Prune(tick);
			due[cell] = tick + Math.Max(1, ticks);
		}

		public void Clear() => due.Clear();

		void Prune(int tick)
		{
			expired.Clear();
			foreach (var kv in due)
				if (tick >= kv.Value)
					expired.Add(kv.Key);

			foreach (var c in expired)
				due.Remove(c);
		}

		/// <summary>
		/// The first cell of <paramref name="cells"/> the look may go to: not skipped (<paramref name="skip"/>: off the map or in view), not cooling, then not
		/// dangerous and reachable (each null = passes). Every danger/reach test counts against <paramref name="maxChecks"/>, shared across calls through
		/// <paramref name="checks"/>; at the cap the search stops.
		/// </summary>
		public bool TryPick(IReadOnlyList<CPos> cells, int tick, Func<CPos, bool> skip, Func<CPos, bool> dangerous, Func<CPos, bool> reachable,
			ref int checks, int maxChecks, out CPos cell)
		{
			cell = default;
			if (cells == null)
				return false;

			for (var i = 0; i < cells.Count; i++)
			{
				var c = cells[i];
				if ((skip != null && skip(c)) || IsCooling(c, tick))
					continue;

				if (dangerous != null || reachable != null)
				{
					if (checks >= maxChecks)
						return false;

					checks++;
					if ((dangerous != null && dangerous(c)) || (reachable != null && !reachable(c)))
						continue;
				}

				cell = c;
				return true;
			}

			return false;
		}
	}
}
