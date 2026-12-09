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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-BLOB-01 F1e E1 (row tl_contest_target; pending/ARMY_BLOB_01_F1E_DESIGN_01.md b04bfea8, Fable PASS C1; S12 E1 delta). Playtest 12-09C: the crawl published field 7 in contest
	/// mode and nothing read IBotContestTargetProvider. The team leader takes a published contest target as a target tier after the focus tier and before the plain pick, re-checked
	/// on the seat's OWN numbers (the ready blob, not the planner's whole-army OwnStrength) with the shared S11 EngageQuote. Pure: no game-world access (the observed enemy at a cell
	/// comes in as a function), no RNG, no static state.
	/// </summary>
	public static class TeamLeadContest
	{
		public const string Taken = "taken";
		public const string NoTargets = "no_targets";
		public const string Stale = "stale";
		public const string BelowLine = "below_line";
		public const string NoLine = "no_line";
		public const string NoOwn = "no_own";
		public const string HomeDefence = "home_defence";
		public const string AllIn = "all_in";

		public readonly struct Pick
		{
			public Pick(string reason, int index, CPos cell, long own, long enemy, int line)
			{
				Reason = reason;
				Index = index;
				Cell = cell;
				Own = own;
				Enemy = enemy;
				Line = line;
			}

			public string Reason { get; }

			/// <summary>The index of the chosen target in the list, -1 when none was chosen.</summary>
			public int Index { get; }

			public CPos Cell { get; }

			public long Own { get; }

			public long Enemy { get; }

			public int Line { get; }

			public bool IsTaken => Reason == Taken;
		}

		/// <summary>Published at <paramref name="tick"/>, read at <paramref name="now"/>: inside the window and never from the future.</summary>
		public static bool Fresh(int tick, int now, int freshTicks) => now >= tick && (long)now - tick <= Math.Max(1, freshTicks);

		/// <summary>A target is superseded when the same field has a newer entry in the list (the planner's latest verdict for that field wins).</summary>
		public static bool Superseded(IReadOnlyList<BotContestTarget> targets, int index)
		{
			var t = targets[index];
			for (var j = 0; j < targets.Count; j++)
				if (j != index && targets[j].FieldIndex == t.FieldIndex && targets[j].Tick > t.Tick)
					return true;

			return false;
		}

		/// <summary>The freshest usable target: fresh, not superseded, with at least one observed enemy cell; ties go to the lower index (the planner's order). -1 = none.</summary>
		public static int Freshest(IReadOnlyList<BotContestTarget> targets, int now, int freshTicks)
		{
			var best = -1;
			if (targets == null)
				return best;

			for (var i = 0; i < targets.Count; i++)
			{
				var t = targets[i];
				if (t.EnemyCells == null || t.EnemyCells.Count == 0 || !Fresh(t.Tick, now, freshTicks) || Superseded(targets, i))
					continue;

				if (best < 0 || t.Tick > targets[best].Tick)
					best = i;
			}

			return best;
		}

		/// <summary>The observed enemy cell nearest <paramref name="from"/> (squared cell distance; ties go to the first listed).</summary>
		public static CPos NearestCell(IReadOnlyList<CPos> cells, CPos from)
		{
			var best = cells[0];
			var bestSq = (long)(best - from).LengthSquared;
			for (var i = 1; i < cells.Count; i++)
			{
				var d = (long)(cells[i] - from).LengthSquared;
				if (d < bestSq)
				{
					best = cells[i];
					bestSq = d;
				}
			}

			return best;
		}

		/// <summary>
		/// The E1 tier. An all-in order and an active home defence never take a contest target (home defence wins; an all-in goes for the main target). A seat without a tier line
		/// (line 0) or without a ready blob value skips the tier. Otherwise the freshest usable target is re-checked on the seat's own numbers: own = the ready blob value
		/// (Fable C1), enemy = the larger of what the seat observes at the chosen cell and the strength the planner observed there (never a sum), and the shared engage line.
		/// Below the line the tier is skipped and the plain pick runs.
		/// </summary>
		public static Pick Choose(IReadOnlyList<BotContestTarget> targets, int now, int freshTicks, CPos from, long ownReady, Func<CPos, long> observedEnemyAt, int linePermille,
			bool homeDefence, bool allIn)
		{
			if (targets == null || targets.Count == 0)
				return new Pick(NoTargets, -1, default, ownReady, 0, linePermille);

			if (allIn)
				return new Pick(AllIn, -1, default, ownReady, 0, linePermille);

			if (homeDefence)
				return new Pick(HomeDefence, -1, default, ownReady, 0, linePermille);

			if (linePermille <= 0)
				return new Pick(NoLine, -1, default, ownReady, 0, linePermille);

			if (ownReady <= 0)
				return new Pick(NoOwn, -1, default, ownReady, 0, linePermille);

			var index = Freshest(targets, now, freshTicks);
			if (index < 0)
				return new Pick(Stale, -1, default, ownReady, 0, linePermille);

			var t = targets[index];
			var cell = NearestCell(t.EnemyCells, from);
			var enemy = EngageQuote.Enemy(observedEnemyAt != null ? observedEnemyAt(cell) : 0, t.EnemyStrength);
			return EngageQuote.Engage(ownReady, enemy, linePermille)
				? new Pick(Taken, index, cell, ownReady, enemy, linePermille)
				: new Pick(BelowLine, index, cell, ownReady, enemy, linePermille);
		}
	}
}
