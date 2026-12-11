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
	// ARMY-ONE-ISSUER-01 B2 (design 02 section 2).
	public static partial class AblationIds
	{
		// sq_one_issuer: the order gate drops an order of a listed issuer (SendUnitToAttackBotModule) for a unit a squad-manager duty holds at a rank it may not take. Needs sq_rank_enforce.
		// Row off = every order of that issuer goes through as before.
		public const string SqOneIssuer = "sq_one_issuer";
	}
}
