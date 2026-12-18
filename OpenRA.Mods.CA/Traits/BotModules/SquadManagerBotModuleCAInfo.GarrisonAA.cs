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
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("AIR-GARRISON-AA-01 master flag (switch row garrison_aa, Fable F1). Off = the old anti-air counts: an enemy garrison never counts.")]
		public readonly bool GarrisonAaOn = false;

		[Desc("AIR-GARRISON-AA-01: an enemy-owned Garrisonable building the bot sees counts as anti-air at this permille of one visible AA unit (learned as air.garrison_assumed_aa_permille, rank 350). Design prior 1000 = one AA unit per garrisoned building. Range 0-4000.")]
		public readonly int GarrisonAssumedAaPermille = 1000;
	}
}
