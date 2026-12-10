#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// FRAGILE-TEMPLATE-01: a marker with no logic. The Cameo rules put BotFragile on the fragile templates
	// (^Superweapon, ^PrimarySuperweapon, the cash-trickler templates, ^IsTechnoBuilding) and on the special cases.
	// The bot reads it with HasTraitInfo<BotFragileInfo>() and unions it with the transitional FragileTypes list.
	[Desc("Marks the actor as fragile for the bot (no runtime logic).")]
	public class BotFragileInfo : TraitInfo
	{
		public override object Create(ActorInitializer init)
		{
			return new BotFragile();
		}
	}

	public sealed class BotFragile { }
}
