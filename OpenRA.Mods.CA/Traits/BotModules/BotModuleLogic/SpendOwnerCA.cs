#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING || CAMEO_DEV_TEST_COMPILE
using System;

namespace OpenRA.Mods.CA.Traits
{
	public enum SpendLane { Income, Army, Grow, Tech, Defence }

	[Flags]
	public enum SpendLanes
	{
		None = 0,
		Income = 1 << (int)SpendLane.Income,
		Army = 1 << (int)SpendLane.Army,
		Grow = 1 << (int)SpendLane.Grow,
		Tech = 1 << (int)SpendLane.Tech,
		Defence = 1 << (int)SpendLane.Defence,
		Buildings = Income | Grow | Tech | Defence,
		Units = Income | Army | Grow | Tech
	}

	public static class SpendOwnerCA
	{
		public const int ProjectionTicks = 1500;
		const int Scale = 1000;

		public static int Position(long bank, long income, int incomeTicks, int low, int high, int pressure)
		{
			var projected = bank + (incomeTicks > 0 ? Math.Max(0, income) * ProjectionTicks / incomeTicks : 0);
			var width = Math.Max(1L, (long)high - low);
			var t = Math.Clamp((projected - low) * Scale / width, 0, Scale);
			var e = t * t * (3000 - 2 * t) / 1000000;
			return (int)(e * Scale / Math.Max(Scale, pressure));
		}

		public static SpendLane First(int e, SpendLanes supported)
		{
			var first = SpendLane.Income;
			var best = -1;
			for (var i = 0; i <= (int)SpendLane.Defence; i++)
			{
				if (((int)supported & (1 << i)) == 0)
					continue;

				var lane = (SpendLane)i;
				var score = lane switch
				{
					SpendLane.Income => (Scale - e) * Scale,
					SpendLane.Army => e * 550,
					SpendLane.Grow => e * 250,
					_ => e * 100
				};
				if (score > best)
				{
					first = lane;
					best = score;
				}
			}

			return first;
		}

		public static string Name(SpendLane lane) => lane switch
		{
			SpendLane.Income => "income",
			SpendLane.Army => "army",
			SpendLane.Grow => "grow",
			SpendLane.Tech => "tech",
			_ => "defence"
		};
	}
}
#endif
