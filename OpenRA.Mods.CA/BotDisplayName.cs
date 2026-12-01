#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors.
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Traits;

namespace OpenRA.Mods.CA
{
	/// <summary>Presentation only. Bot seats can share a client index or a raw lobby name.</summary>
	public static class BotDisplayName
	{
		static readonly ConditionalWeakTable<Player, string> Names = new();

		public static string For(Player player)
		{
			if (!player.IsBot || string.IsNullOrEmpty(player.BotType))
				return player.PlayerName;

			if (Names.TryGetValue(player, out var name))
				return name;

			var index = Array.IndexOf(player.World.Players, player);
			return index < 0 ? player.InternalName : Names.GetValue(player, p => Resolve(p, index));
		}

		static string Resolve(Player player, int index)
		{
			var number = 1;
			for (var i = 0; i < index; i++)
				if (player.World.Players[i].BotType == player.BotType)
					number++;

			var info = player.World.Map.Rules.Actors[SystemActors.Player].TraitInfos<IBotInfo>()
				.FirstOrDefault(b => b.Type == player.BotType);
			var type = info != null && FluentProvider.TryGetMessage(info.Name, out var translated)
				? translated
				: $"{char.ToUpperInvariant(player.BotType[0])}{player.BotType[1..]} AI";
			return $"{type} {number}";
		}
	}
}
