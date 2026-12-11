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
	// ARMY-ONE-ISSUER-01 B2 (row sq_one_issuer). Off in code and in @classic; armed in the six generic blocks. Inert without SqRankEnforce (code gate).
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("ARMY-ONE-ISSUER-01 B2 (row sq_one_issuer; needs SqRankEnforce): the order gate drops an order of a listed issuer (SendUnitToAttackBotModule) for a unit that a squad-manager duty holds",
			"at a rank that issuer may not take (reason duty_held:<duty>); an idle pool unit passes. Off in code and classic.")]
		public readonly bool SqOneIssuer = false;
	}
}
