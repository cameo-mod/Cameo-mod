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
	/// TEAM-REPUSH-01 (row guard_draft_sized_01), the pure part. The standing draft of the home guard (PrepositionDefenceTick: predicted attack, own protection
	/// request, ally defend, ally assist) took every draftable unit of the pool on every pass: in the 6v6 of 2026-12-22, 838 of 1,159 new units went into the
	/// home defence this way and the team's free army stayed at 0-7 units. The draft now stops when the guard covers the value the channel carries.
	/// </summary>
	public static class GuardDraftCA
	{
		public const string MarginKnob = "guard.draft_margin_pct";
		public const int MinMargin = 100;
		public const int MaxMargin = 400;

		/// <summary>An ally answer carries the ally's own army value, which is no measure of the attack on it: at most this share of what the seat could field.</summary>
		public const int AllyShareCapPercent = 50;

		/// <summary>A predicted attack carries every predicted group inside the preposition window, never less than the selected group.</summary>
		public static long ThreatCarried(long selected, long groupsInWindow) => Math.Max(Math.Max(0, selected), groupsInWindow);

		/// <summary>The most the guard is filled to for this channel, after the margin; -1 = no cap. <paramref name="ownValue"/> = the guard plus the draftable pool.</summary>
		public static long TargetCap(bool allyAnswer, long ownValue) => allyAnswer ? Math.Max(0, ownValue) * AllyShareCapPercent / 100 : -1;

		/// <summary>The value the guard must cover: what the channel carries, never above the cap.</summary>
		public static long Need(long carried, long cap)
		{
			var need = Math.Max(0, carried);
			return cap >= 0 ? Math.Min(need, cap) : need;
		}

		/// <summary>
		/// How many of the draftable units (in draft order) join the guard. A band, so a unit is not taken and left in turns: nothing while the guard still covers
		/// the need; once it is below, the guard is filled to need x margin, never above <paramref name="cap"/> (-1 = none). A need of 0 or less (unknown) still fills the guard to <paramref name="minUnits"/>.
		/// </summary>
		public static int Units(IReadOnlyList<int> values, long held, int guardUnits, long need, int marginPercent, int minUnits, long cap = -1)
		{
			var take = 0;
			if (need > 0 && held < need)
			{
				var target = need * Math.Clamp(marginPercent, MinMargin, MaxMargin) / 100;
				if (cap >= 0)
					target = Math.Min(target, cap);

				while (take < values.Count && held < target)
					held += Math.Max(0, values[take++]);
			}

			while (take < values.Count && guardUnits + take < minUnits)
				take++;

			return take;
		}
	}

	// Row off = the draft takes every draftable unit, as in build 2.
	public static partial class AblationIds
	{
		public const string GuardDraftSized01 = "guard_draft_sized_01";
	}
}
