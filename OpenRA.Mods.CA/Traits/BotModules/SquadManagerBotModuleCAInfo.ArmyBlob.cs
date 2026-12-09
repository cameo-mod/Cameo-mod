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
	// ARMY-BLOB-01 (F1, USER 12-09 "please fix everything"). The switches default to false (@classic keeps them); the personalities arm them in ai.yaml.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("ARMY-BLOB-01 F1a (release switch; the DEV row is tl_civilian_last). On: the team order target is a garrisoned civilian building only when the pick finds no other " +
			"observed enemy target (army, production, expansion), or when that building blocks the push: it sits within TeamLeadCivilianBlockCells of the line from home to the target. " +
			"Off = a garrisoned civilian is picked like any enemy building.")]
		public readonly bool TeamLeadCivilianLast = false;

		[Desc("ARMY-BLOB-01 F1a: a garrisoned civilian building within this many cells of the push line blocks the push and is the target first (its garrison's reach plus a margin; 2-15).")]
		public readonly int TeamLeadCivilianBlockCells = 7;
	}
}
