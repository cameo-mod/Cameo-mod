#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// DOCTRINE-FINISH-01 (a): the hold that lets a tier-unlocking doctrine finish. It starts when the bank cannot pay the doctrine's next tick, and ends when the doctrine
	/// is done or gone, when the bank covers all that is left to pay, or twice the doctrine's build time after its first start (a safety budget: that doctrine never holds
	/// again).
	/// Pure, no world access.
	/// </summary>
	public sealed class TierFinishHold
	{
		/// <summary>The longest hold, in build times of the held doctrine.</summary>
		public const int MaxBuildTimes = 2;

		object doctrine;
		int since = -1;

		public bool Holding { get; private set; }

		/// <summary>The hold ran into its time bound for the current doctrine.</summary>
		public bool Spent { get; private set; }

		/// <summary>What one tick of the item costs, rounded up; at least 1.</summary>
		public static int PerTick(int totalCost, int totalTime) => Math.Max(1, (int)(((long)Math.Max(0, totalCost) + Math.Max(1, totalTime) - 1) / Math.Max(1, totalTime)));

		/// <summary>One read. <paramref name="item"/> = the doctrine being paid for now (null = none), compared by reference.</summary>
		public bool Step(int now, object item, int totalCost, int totalTime, int remainingCost, long bank)
		{
			if (item == null || remainingCost <= 0)
			{
				doctrine = null;
				Spent = false;
				return Holding = false;
			}

			if (!ReferenceEquals(item, doctrine))
			{
				doctrine = item;
				Spent = false;
				Holding = false;
				since = -1;
			}

			if (Spent)
				return false;

			// The clock runs from the first start, also while the hold is off in between.
			if (since >= 0 && (long)now - since >= (long)MaxBuildTimes * Math.Max(1, totalTime))
			{
				Spent = true;
				return Holding = false;
			}

			if (!Holding)
			{
				if (bank >= PerTick(totalCost, totalTime))
					return false;

				if (since < 0)
					since = now;

				return Holding = true;
			}

			return Holding = bank < remainingCost;
		}

		/// <summary>What S9 may still offer while the hold is on: the anti-air the bot still needs, in its own order, as far as it can be built. Nothing else.</summary>
		public static string[] Passing(ICollection<string> buildable, IEnumerable<string> antiAirNeeded) => antiAirNeeded.Where(buildable.Contains).ToArray();
	}
}
