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
using System.IO;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules
{
	// M2-e S1 (M2E_STRICT_ARMING_AUDIT_DESIGN_02 section 2, step 1): the one door for squad orders. S1 changes no behaviour: the door queues exactly what its caller
	// queued. The site id is the caller's file name and line, taken at compile time (never a path). DEV builds count the orders per site; release builds compile the
	// counter out. Strict arming (later slices) is the only change that makes the door refuse anything.
	public static class SquadOrderDoor
	{
		public static void Issue(IBot bot, Order order, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
		{
#if CAMEO_DEV_LOGGING
			Count(Path.GetFileName(file) + ":" + line);
#endif
			bot.QueueOrder(order);
		}

#if CAMEO_DEV_LOGGING
		static readonly Dictionary<string, int> DevIssuedCounts = new();

		static void Count(string site)
		{
			DevIssuedCounts.TryGetValue(site, out var n);
			DevIssuedCounts[site] = n + 1;
		}

		// DEV only: orders issued per site id since the last reset. Read by the DEV row writer (a later S1 step).
		public static IReadOnlyDictionary<string, int> DevIssued => DevIssuedCounts;
#endif
	}
}
