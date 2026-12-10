#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// FRAGILE-TEMPLATE-01: a marker with no logic. The Cameo rules put BotFragile on the fragile templates
	// (^Superweapon, ^PrimarySuperweapon, the cash-trickler templates, ^IsTechnoBuilding) and on the special cases.
	// The bot never reads the marker alone: it reads it through BotFragileRule.IsFragile.
	[Desc("Marks the actor as fragile for the bot (no runtime logic).")]
	public class BotFragileInfo : TraitInfo
	{
		public override object Create(ActorInitializer init)
		{
			return new BotFragile();
		}
	}

	public sealed class BotFragile { }

	/// <summary>
	/// The one fragility rule: a marked actor is fragile only when it is a Building that a player queue can build.
	/// Neutral map derricks (no Buildable), units (no Building) and Queue: Null upgrade states are not fragile.
	/// </summary>
	public static class BotFragileRule
	{
		public static bool IsFragile(ActorInfo info) =>
			info.HasTraitInfo<BotFragileInfo>() && info.HasTraitInfo<BuildingInfo>()
			&& info.TraitInfos<BuildableInfo>().Any(b => b.Queue.Any(q => q != "Null"));
	}
}
