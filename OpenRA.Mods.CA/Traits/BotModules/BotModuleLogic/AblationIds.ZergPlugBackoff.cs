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
	// ZERG-LEARN-01 row. Owner: Code Monkey.
	// Off = the plug retry backoff, the cap and the settle window are the priors (no learned read); on = read through IBotLearnedKnobs.
	public static partial class AblationIds
	{
		public const string ZergPlugBackoffLearn = "zerg_plug_backoff_learn";
	}
}
