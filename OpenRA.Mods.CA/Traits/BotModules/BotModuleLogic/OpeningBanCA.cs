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
	// OPENING-ALL-FACTIONS-01: the hard opening ban (USER 11-22; Opus CAT_03 M3: production STARTS count, power plants never count). Fixed safety limits.
	public sealed class OpeningBanCA
	{
		public const int MaxBarracksStarts = 2;
		public const int RefineryByNonPowerStart = 4;

		// A refinery that is offered but never started (no field, no site, no cash) must not stop the base: the wait for it ends for good after this,
		// the same length as the second-refinery hold (Ref2StallTicks).
		public const int RefineryWaitBoundTicks = 750;

		int barracksStarts;
		int otherStarts;
		int waitSince = -1;
		bool waitReleased;

		/// <summary>True from the first refinery start (or a refinery owned): the ban has nothing left to hold.</summary>
		public bool Over { get; private set; }

		public void SeenRefinery() => Over = true;

		public void Started(bool isPower, bool isBarracks, bool isRefinery)
		{
			if (isRefinery)
				Over = true;

			if (Over || isPower)
				return;

			otherStarts++;
			if (isBarracks)
				barracksStarts++;
		}

		public bool HoldsBarracks(bool isBarracks) => !Over && isBarracks && barracksStarts >= MaxBarracksStarts;

		/// <summary>The next start that is not a power plant has to be the refinery.</summary>
		public bool AtRefineryTurn => !Over && !waitReleased && otherStarts >= RefineryByNonPowerStart - 1;

		/// <summary>Asked for a start that is neither a power plant nor a refinery. True = it waits for the refinery.
		/// A defence while the base is threatened never waits (USER 11-22).</summary>
		public bool HoldsForRefinery(int now, bool refineryStartable, bool defenceUnderThreat)
		{
			if (!AtRefineryTurn || defenceUnderThreat)
				return false;

			if (!refineryStartable)
			{
				waitSince = -1;
				return false;
			}

			if (waitSince < 0)
				waitSince = now;

			if (now - waitSince <= RefineryWaitBoundTicks)
				return true;

			waitReleased = true;
			return false;
		}
	}
}
