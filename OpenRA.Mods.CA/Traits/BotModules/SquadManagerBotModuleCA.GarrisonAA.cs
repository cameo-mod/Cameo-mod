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

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		// AIR-GARRISON-AA-01 (rank 350): the learned permille of one AA unit that an enemy garrison counts for. Read through
		// RefineryLearn.Resolve; with no provider, or no learned value yet, the Info prior is used.
		public const string GarrisonAssumedAaKnob = "air.garrison_assumed_aa_permille";

		AblationLatch ablateGarrisonAa;

		// Switch row garrison_aa (Fable F1): the Info flag, armed in ai.yaml, and the ablation. Off = the old anti-air counts.
		internal bool GarrisonAaOn => Info.GarrisonAaOn && !ablateGarrisonAa.Off(Player, AblationIds.GarrisonAa);

		IBotLearnedKnobs garrisonAaKnobs;
		bool garrisonAaKnobsResolved;

		internal int GarrisonAssumedAaPermille
		{
			get
			{
				if (!garrisonAaKnobsResolved)
				{
					garrisonAaKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
					garrisonAaKnobsResolved = true;
				}

				return RefineryLearn.Resolve(garrisonAaKnobs, GarrisonAssumedAaKnob, Info.GarrisonAssumedAaPermille, 0, 4000);
			}
		}
	}
}
