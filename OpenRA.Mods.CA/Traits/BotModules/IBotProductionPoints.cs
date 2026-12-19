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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// MCV-PROMO-GATE-01 read seam: a producer whose finished items spend a player point (Mods.Cameo UsePointsOnProduction, which takes the point
	/// when the item FINISHES). The bot module in this assembly cannot see that trait, so the producer actor publishes it through this interface:
	/// the points the player holds now and whether a given item spends one. Read-only, no orders, no RNG.
	/// </summary>
	public interface IBotProductionPoints
	{
		/// <summary>The points the owner holds now (earned and not yet spent).</summary>
		int Points { get; }

		/// <summary>Finishing <paramref name="actorName"/> on this producer spends a point.</summary>
		bool Spends(string actorName);
	}
}
