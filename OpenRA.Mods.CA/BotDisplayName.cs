#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors.
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

namespace OpenRA.Mods.CA
{
	/// <summary>Presentation only. Bot seats can share a client index or a raw lobby name.</summary>
	public static class BotDisplayName
	{
		public static string For(Player player)
		{
			if (!player.IsBot || string.IsNullOrEmpty(player.BotType))
				return player.PlayerName;

			// One source of truth: the engine name that tooltips and objectives also show.
			// The engine only caches a settled bot number, so this cannot freeze at "... 0".
			return player.ResolvedPlayerName;
		}
	}
}
