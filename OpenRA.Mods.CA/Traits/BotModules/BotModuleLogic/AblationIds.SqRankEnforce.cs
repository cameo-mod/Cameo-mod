#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// ARMY-ONE-ISSUER-01 B1 (design 02 705f1711, Fable review C1/N1-N3).
	public static partial class AblationIds
	{
		// sq_rank_enforce: a release-present unit -> duty map; the own-base defence does not take an ally defender from a squad (unless the core falls), the stalemate breaker does not
		// take defenders, and a guard-lent unit serves only its own order (or goes back to the guard). Row off = every take as before.
		public const string SqRankEnforce = "sq_rank_enforce";
	}
}
