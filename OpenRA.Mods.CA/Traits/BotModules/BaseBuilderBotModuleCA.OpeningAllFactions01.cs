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
	// OPENING-ALL-FACTIONS-01: the module side (one opening per player, shared by every building queue). See OpeningBanCA.
	public partial class BaseBuilderBotModuleCA
	{
		readonly OpeningBanCA openingBan = new();
		AblationLatch ablateOpeningAllFactions;

		public bool OpeningAllFactionsArmed => Info.OpeningAllFactions && switchesActive && !ablateOpeningAllFactions.Off(player, AblationIds.OpeningAllFactions01);

		/// <summary>The barracks-first opening applies to this faction. A faction with no barracks to offer skips the step.</summary>
		public bool BarracksFirstFaction => OpeningAllFactionsArmed || Info.BarracksBeforeRefineryFactions.Contains(player.Faction.InternalName);

		public OpeningBanCA OpeningBan
		{
			get
			{
				if (!openingBan.Over && (RefineryEverOwned || RefineryCountWithQueued() > 0))
					openingBan.SeenRefinery();

				return openingBan;
			}
		}

		void NoteOpeningBanStart(string name) =>
			openingBan.Started(Info.PowerTypes.Contains(name), Info.BarracksTypes.Contains(name), Info.RefineryTypes.Contains(name));
	}
}
