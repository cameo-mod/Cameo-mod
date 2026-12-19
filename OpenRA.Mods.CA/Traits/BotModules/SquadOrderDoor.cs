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
		static readonly Dictionary<(string File, int Line), int> DevIssuedCounts = new();

		public static void Issue(IBot bot, Order order, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
		{
			DevIssuedCounts.TryGetValue((file, line), out var n);
			DevIssuedCounts[(file, line)] = n + 1;
			bot.QueueOrder(order);
		}

		// DEV only: orders issued per (caller file, caller line) since the process started. The S1b row writer must snapshot and reset it per game.
		public static IReadOnlyDictionary<(string File, int Line), int> DevIssued => DevIssuedCounts;
#else
		public static void Issue(IBot bot, Order order) => bot.QueueOrder(order);
#endif
	}
}
