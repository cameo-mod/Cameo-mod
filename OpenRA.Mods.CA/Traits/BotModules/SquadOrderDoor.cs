#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules
{
	// M2-e S1 (M2E_STRICT_ARMING_AUDIT_DESIGN_02 section 2, step 1): the one door for squad orders. S1 changes no behaviour: the door queues exactly what its caller
	// queued. DEV builds take the caller's file and line at compile time and count the orders per site; release builds have no caller information at all, so no
	// builder path is compiled into the release assembly. Strict arming (later slices) is the only change that makes the door refuse anything.
	public static class SquadOrderDoor
	{
#if CAMEO_DEV_LOGGING
		// DEV only (S1b): the orders issued at one site for one seat. FirstTick and LastTick are the world ticks of the first and the last order.
		public sealed class DevSiteTally
		{
			public int Issued;
			public int FirstTick;
			public int LastTick;
		}

		static readonly Dictionary<(OpenRA.Player Seat, string File, int Line), DevSiteTally> DevIssuedCounts = new();

		public static void Issue(IBot bot, Order order, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
		{
			var key = (bot.Player, file, line);
			var tick = bot.Player.PlayerActor.World.WorldTick;
			if (!DevIssuedCounts.TryGetValue(key, out var tally))
			{
				tally = new DevSiteTally { FirstTick = tick };
				DevIssuedCounts[key] = tally;
			}

			tally.Issued++;
			tally.LastTick = tick;
			bot.QueueOrder(order);
		}

		// DEV only: returns the tallies since the last take and clears them. The S1b row writer takes them once per game, at game over.
		public static Dictionary<(OpenRA.Player Seat, string File, int Line), DevSiteTally> DevTakeAndReset()
		{
			var taken = new Dictionary<(OpenRA.Player Seat, string File, int Line), DevSiteTally>(DevIssuedCounts);
			DevIssuedCounts.Clear();
			return taken;
		}
#else
		public static void Issue(IBot bot, Order order) => bot.QueueOrder(order);
#endif
	}
}
