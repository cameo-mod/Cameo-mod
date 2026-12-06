#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// DEFENCE-READY-01 (DEFENCE_READY_DESIGN_03 d264ff48): the lane threat forecast that the base builder reads. Slice 1 uses only the hold question
	/// (USER D1); the implementer (DefenceReadinessBotModule) and the timing, type, need and budget questions come with DR-1 to DR-4.
	/// Fog-honest by contract: an implementer answers from units it has seen, its fog memory and remembered hits only.
	/// </summary>
	public interface IBotDefenceReadiness
	{
		/// <summary>True when the READY defence <paramref name="item"/> should wait for a forecast arrival on its lane; <paramref name="etaTicks"/> is the
		/// forecast time until that arrival. The base builder holds it only inside the READY watchdog's clock (never longer than ReadyWatchdogTicks).</summary>
		bool WantsHold(string item, out int etaTicks);
	}
}
