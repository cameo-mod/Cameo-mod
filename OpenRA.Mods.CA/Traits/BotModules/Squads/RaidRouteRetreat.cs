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

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	public enum RaidRetreat
	{
		None,

		/// <summary>The observed enemy combat value near the squad reached the retreat ratio of the squad's own value.</summary>
		Contact,

		/// <summary>The squad lost the window loss percent of its value inside the window.</summary>
		Loss,
	}

	/// <summary>
	/// The retreat decision of a small raid squad (RAID-ROUTE-01 design note, section 2.5). Inputs are the squad's own values and what it SEES (visible or remembered enemy combat value near it); nothing the
	/// player cannot see. A <paramref name="retreatRatioMilli"/> of 0 (a yaml-only setting; a learned value is never below 0.05) switches the contact rule off: the squad then retreats on the loss window only.
	/// </summary>
	public static class RaidRouteRetreat
	{
		public static RaidRetreat Decide(long ownValue, long enemyNearValue, long lostInWindow, long valueAtWindowStart, int retreatRatioMilli, int lossWindowPct)
		{
			if (lossWindowPct > 0 && valueAtWindowStart > 0 && lostInWindow * 100 >= (long)lossWindowPct * valueAtWindowStart)
				return RaidRetreat.Loss;

			if (retreatRatioMilli > 0 && enemyNearValue > 0 && enemyNearValue * 1000 >= Math.Max(0, ownValue) * retreatRatioMilli)
				return RaidRetreat.Contact;

			return RaidRetreat.None;
		}
	}
}
