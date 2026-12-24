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
	// M2-e S3b-1 (restraint row squad_remove_drain).
	public static partial class AblationIds
	{
		// SquadManagerBotModuleCAInfo.SquadRemoveDrain: a unit that leaves a squad for the pool keeps its squad lease for the drain window.
		// Off = released at once, as before.
		public const string SquadRemoveDrain = "squad_remove_drain";
	}
}
