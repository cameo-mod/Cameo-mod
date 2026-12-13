#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// BWM step 6 (M3-b) DEV parity harness. Verify is on only in a DEV build (CAMEO_DEV_LOGGING) with the environment variable
	// CAMEO_DANGER_FEED_VERIFY=1, and only for a reader whose DangerFeed* switch is on and whose feed is armed. Then the reader's legacy
	// attack response keeps driving the LIVE state (the bot plays exactly as the legacy path), the feed drives a SHADOW copy of the same
	// state, and every drain compares the two digests. A release build has Verify as the constant false: every verify branch is dead code
	// and nothing is logged. Mismatches are logged to the DEV debug channel; each reader counts them (DangerFeedMismatches).
	public static class DangerFeedParity
	{
#if CAMEO_DEV_LOGGING
		public static readonly bool Verify = Environment.GetEnvironmentVariable("CAMEO_DANGER_FEED_VERIFY") == "1";
#else
		public const bool Verify = false;
#endif

		// True when the live and shadow digests are equal. A mismatch is logged in a DEV build; the caller counts it.
		public static bool Check(string reader, int tick, string live, string shadow)
		{
			if (live == shadow)
				return true;

#if CAMEO_DEV_LOGGING
			Log.Write("debug", $"DANGER-FEED-PARITY MISMATCH reader={reader} tick={tick} live={live} shadow={shadow}");
#endif
			return false;
		}
	}
}
