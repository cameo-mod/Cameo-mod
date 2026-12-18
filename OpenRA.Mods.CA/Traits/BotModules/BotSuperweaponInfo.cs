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
	// PROD-FIX-02 A: a marker with no logic. The Cameo rules put BotSuperweapon on the superweapon templates
	// (^Superweapon, ^PrimarySuperweapon inherits it) and on the armed superweapons that inherit ^Defense instead.
	// It replaces the fixed SemanticSuperweaponTypes list (USER 12-13: no fixed type lists), so a new faction whose
	// superweapon inherits the template is classified with no bot edit.
	[Desc("Marks the actor as a superweapon for the bot (no runtime logic).")]
	public class BotSuperweaponInfo : TraitInfo
	{
		public override object Create(ActorInitializer init)
		{
			return new BotSuperweapon();
		}
	}

	public sealed class BotSuperweapon { }
}
