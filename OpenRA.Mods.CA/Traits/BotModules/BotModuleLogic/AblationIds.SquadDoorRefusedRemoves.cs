#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// M2-e S3 (restraint row squad_door_refused_removes).
	public static partial class AblationIds
	{
		// SquadManagerBotModuleCAInfo.SquadDoorRefusedRemoves: a unit whose squad lease claim is refused leaves the squad list that took it,
		// at the end of that list write. Off = the heartbeat hands it off as before.
		public const string SquadDoorRefusedRemoves = "squad_door_refused_removes";
	}
}
