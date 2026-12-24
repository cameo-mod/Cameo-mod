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
	/// E1-c (design a6f14862 section 6): when the DEV row `enemy_estimate` is written. A regular row per enemy every RegularTicks, plus a change row at once when
	/// located, unlocated or unseen moved by more than a tenth since that enemy's last row. Change rows are capped per bot (ChangeRowsPerWindow in ChangeWindowTicks);
	/// a capped row is counted, never lost silently. The three numbers are log budgets (design section 5: fixed, not behaviour). Pure: no clock, no game state.
	/// </summary>
	internal sealed class EstimateRowCadence
	{
		public const int RegularTicks = 750;
		public const int ChangeWindowTicks = 150;
		public const int ChangeRowsPerWindow = 4;

		public enum Verdict : byte
		{
			None,
			Regular,
			Change,
		}

		/// <summary>What one enemy's last written row held.</summary>
		public struct Last
		{
			public bool Written;
			public int Tick;
			public long Located;
			public long Unlocated;
			public long Unseen;

			/// <summary>A change row of this enemy is held back by the cap and was counted (once, however often it is tried again).</summary>
			public bool Held;
		}

		bool windowOpen;
		int windowStart;
		int changeRows;

		/// <summary>Changes the cap held back, for the whole game: a held change counts once, not once per pass it is tried again. Written on every row, so a dropped row cannot hide it.</summary>
		public int RowsCapped { get; private set; }

		/// <summary>More than a tenth away from the value of the last row. From 0, any value above 0 is a move.</summary>
		public static bool Moved(long before, long now)
		{
			var delta = now > before ? now - before : before - now;
			return delta > Math.Abs(before) / 10;
		}

		// All readers draw change rows from this bot's one window. Count retries only once.
		internal bool Admit(int tick, bool regular, ref bool held)
		{
			if (!regular)
			{
				if (!windowOpen || tick - windowStart >= ChangeWindowTicks)
				{
					windowOpen = true;
					windowStart = tick;
					changeRows = 0;
				}

				if (changeRows >= ChangeRowsPerWindow)
				{
					if (!held)
						RowsCapped++;
					held = true;
					return false;
				}

				changeRows++;
			}

			held = false;
			return true;
		}

		/// <summary>The verdict for one enemy at this pass. A written verdict (Regular or Change) stores the numbers as the enemy's last row.</summary>
		public Verdict Decide(ref Last last, int tick, long located, long unlocated, long unseen)
		{
			var verdict = Verdict.None;
			if (!last.Written || tick - last.Tick >= RegularTicks)
				verdict = Verdict.Regular;
			else if (Moved(last.Located, located) || Moved(last.Unlocated, unlocated) || Moved(last.Unseen, unseen))
			{
				if (Admit(tick, false, ref last.Held))
					verdict = Verdict.Change;
			}

			if (verdict != Verdict.None)
			{
				last.Written = true;
				last.Held = false;
				last.Tick = tick;
				last.Located = located;
				last.Unlocated = unlocated;
				last.Unseen = unseen;
			}

			return verdict;
		}
	}
}
