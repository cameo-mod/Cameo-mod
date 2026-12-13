#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT_ARMY_ESTIMATE_AND_CONTEST_RAMP_DESIGN_02 section 2.4 (slice E0, shadow): the bot's OWN production figures over a sliding window (learned est.own_window_ticks, prior 3000),
	/// the mirror the estimate applies to an enemy it cannot see. Pure integer maths over cumulative samples: the host adds (tick, army value produced so far,
	/// all value produced so far) once per memory pass; nothing here reads a world, an actor or an enemy.
	/// </summary>
	internal sealed class EnemyEstimateOwnWindow
	{
		readonly Queue<(int Tick, long Army, long Total)> samples = new();
		(int Tick, long Army, long Total) latest;
		bool any;

		/// <summary>Adds the cumulative counters at <paramref name="tick"/> and drops samples that fell out of the window (the oldest sample still inside it, or the one just before it, stays as the baseline).
		/// The window length is the learned est.own_window_ticks, read each pass by the host.</summary>
		public void Add(int tick, long armyCumulative, long totalCumulative, int windowTicks)
		{
			windowTicks = System.Math.Max(1, windowTicks);
			latest = (tick, armyCumulative, totalCumulative);
			any = true;
			samples.Enqueue(latest);
			while (samples.Count > 1)
			{
				var second = SecondOldest();
				if (second.Tick > tick - windowTicks)
					break;

				samples.Dequeue();
			}
		}

		(int Tick, long Army, long Total) SecondOldest()
		{
			var first = true;
			foreach (var sample in samples)
			{
				if (first)
				{
					first = false;
					continue;
				}

				return sample;
			}

			return latest;
		}

		/// <summary>Own army value produced per tick per own production building over the window, times 1000. 0 before two samples exist or with no production building.</summary>
		public long RatePerBuildingMilli(int productionBuildings)
		{
			if (!any || samples.Count < 2 || productionBuildings <= 0)
				return 0;

			var baseline = samples.Peek();
			var elapsed = latest.Tick - baseline.Tick;
			if (elapsed <= 0)
				return 0;

			var produced = latest.Army - baseline.Army;
			return produced <= 0 ? 0 : produced * 1000 / elapsed / productionBuildings;
		}

		/// <summary>The army share of everything the bot produced over the window, per mille; 0 when nothing was produced (the core then applies its floor).</summary>
		public int SharePermille()
		{
			if (!any || samples.Count < 2)
				return 0;

			var baseline = samples.Peek();
			var total = latest.Total - baseline.Total;
			if (total <= 0)
				return 0;

			var army = System.Math.Max(0, latest.Army - baseline.Army);
			return (int)System.Math.Min(1000, army * 1000 / total);
		}
	}
}
