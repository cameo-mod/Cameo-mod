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

namespace OpenRA.Mods.CA.Traits
{
	// LEARN-SIGNAL-PRODUCERS-02: the pure rules of the two producers. Only decisions that a 25% change of the value could turn count,
	// and both signs come from the same decisions. The game result is never an input.

	/// <summary>Harvester value per refinery: what the docks of the own plain refineries show while the norm is met.</summary>
	public sealed class HarvNormSignalCA
	{
		public const int Floor = 3;
		public const int Window = 4;
		public const int OreRadiusCells = 10;

		readonly Dictionary<uint, (int Idle, int Waiting)> refineries = new();
		long norm;
		int looks;

		/// <summary>The bought harvesters meet the demand, and a value 25% higher would ask for one more.</summary>
		public static bool Marginal(long live, long demand) => demand > 0 && live >= demand && live * 4 < demand * 5;

		public void Reset()
		{
			refineries.Clear();
			looks = 0;
		}

		/// <summary>One marginal look begins. A changed norm starts the window again.</summary>
		public void Begin(long currentNorm)
		{
			if (currentNorm != norm)
				Reset();

			norm = currentNorm;
			looks++;
		}

		/// <summary>
		/// One plain refinery of this look: the clients its docks hold a place for (a truck on its way is use), the most trucks that are at one of its
		/// docks (two at one dock is a wait) and whether it has ore near it.
		/// </summary>
		public void Note(uint refinery, int reserved, int atOneDock, bool ore)
		{
			refineries.TryGetValue(refinery, out var seen);
			refineries[refinery] = (seen.Idle + (ore && reserved == 0 ? 1 : 0), seen.Waiting + (atOneDock >= 2 ? 1 : 0));
		}

		/// <summary>
		/// Null while the window is open. Then +1 (a refinery with ore stayed idle in every look, none had a wait), -1 (a refinery had a wait in half
		/// of the looks, none stayed idle) or 0, and the window starts again.
		/// </summary>
		public int? Vote()
		{
			if (looks < Window)
				return null;

			var idle = false;
			var waiting = false;
			foreach (var seen in refineries.Values)
			{
				idle |= seen.Idle == Window;
				waiting |= seen.Waiting * 2 >= Window;
			}

			Reset();
			return idle == waiting ? 0 : idle ? 1 : -1;
		}
	}

	/// <summary>Production capacity surplus factor: a decision near its threshold, read again one horizon later.</summary>
	public static class ProdCapSignalCA
	{
		public const int Floor = 3;

		/// <summary>The free cash a busy economy needs above the reserve before a production building is added.</summary>
		public static long Threshold(long spendable, int surplusPermille) => spendable * Math.Max(1, surplusPermille) / 1000;

		/// <summary>The free cash is within 25% of the threshold, so a 25% change of the factor could turn the decision.</summary>
		public static bool Marginal(long bank, long reserve, long spendable, int surplusPermille)
		{
			var threshold = Threshold(spendable, surplusPermille);
			var free = bank - Math.Max(0, reserve);
			return threshold > 0 && free * 4 >= threshold * 3 && free * 4 <= threshold * 5;
		}

		/// <summary>
		/// +1 (ask for more surplus: the money ran out), -1 (ask for less: every queue that could build is building and money still stands above the
		/// threshold) or 0. <paramref name="idleCanBuild"/> is an idle unit queue with a buildable unit, <paramref name="idleCanPay"/> one whose unit the free cash covers.
		/// </summary>
		public static int Sign(long free, long threshold, bool idleCanBuild, bool idleCanPay)
		{
			// An unpayable idle queue only says "the money ran out" while the money is also under the threshold.
			if (free <= 0 || (free < threshold && idleCanBuild && !idleCanPay))
				return 1;

			return !idleCanBuild && threshold > 0 && free > threshold ? -1 : 0;
		}
	}
}
