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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// R3 (b): the owed accumulator's pure step. Priority only: an owed share never blocks a unit and never counts money.
	/// </summary>
	public static class RoleOwed
	{
		/// <summary>One roll pick: the role owes its share of one pick (a fraction, 0..1) and the picked role pays one. The result stays in [0, horizon].</summary>
		public static double Step(double owed, double share, bool picked, int horizon) =>
			Math.Clamp(owed + share - (picked ? 1 : 0), 0, Math.Max(1, horizon));

		/// <summary>The owed boost in percent: 0 with nothing owed, 100 with a full horizon owed (never above 100).</summary>
		public static int BoostPct(double owed, int horizon) =>
			(int)Math.Min(100, Math.Max(0, 100 * owed / Math.Max(1, horizon)));
	}
}
