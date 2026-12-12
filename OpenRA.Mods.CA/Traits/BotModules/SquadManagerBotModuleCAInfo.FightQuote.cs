#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("E4-b ONE FIGHT QUOTE (design 02 section 2.8): the team order's enemy at the target adds the learned unlocated share (est.fight_unlocated_permille) of the " +
			"enemy estimate's UnlocatedAt, through BotFightQuote.EnemyAt. Mobile = the seen army and the region's remembered army; static = the seen and the remembered defences within the radius (design 02 addendum 03). Needs the team leader. Off in code.")]
		public readonly bool FightQuoteOne = false;
	}
}
