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
	/// <summary>
	/// The one defence clause (design 02 addendum 03, Fable point 3): a static defence is a building that has an attack trait or a defence target type.
	/// The fog memory's Defence flag (record and classify), the situation's IsDefence (the seen split of the fight quote) call this; the caller
	/// supplies whether its target types overlap the defence types, because the observed actor and the info read them from different sources.
	/// </summary>
	public static class BotDefenceTest
	{
		public static bool IsStaticDefence(bool isBuilding, bool hasAttackBase, bool targetsDefence) => isBuilding && (hasAttackBase || targetsDefence);
	}
}
