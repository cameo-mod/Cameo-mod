#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-LINK-01 F2 (ablation row crawl_link_bot_cap; PLAYTEST_20261210_6V6_BEHAV_RCA_01 A, F-A3): the per-bot rolling budget of paid crawl links across ALL target fields, on top of the TF-1
	/// per-target allowance. TF-1 opens a fresh episode for every new target field, so in the 12-10 6v6 one bot admitted links toward 57 distinct fields with "count 0/4" on 107 of 127 admissions.
	/// A link counts from the tick its claim became paid (TF-1 Reconcile saw it in production) for <c>windowTicks</c>. Pure and world-free, for the tests.
	/// </summary>
	public sealed class CrawlLinkBotCap
	{
		readonly Queue<int> paidTicks = new();

		/// <summary>Records <paramref name="links"/> links paid at <paramref name="tick"/> (0 or less records nothing).</summary>
		public void Record(int tick, int links)
		{
			for (var i = 0; i < links; i++)
				paidTicks.Enqueue(tick);
		}

		/// <summary>The paid links still inside the window ending at <paramref name="tick"/> (a link paid at t counts while tick - t &lt; windowTicks). Drops the older ones.</summary>
		public int InWindow(int tick, int windowTicks)
		{
			while (paidTicks.Count > 0 && tick - paidTicks.Peek() >= windowTicks)
				paidTicks.Dequeue();

			return paidTicks.Count;
		}

		/// <summary>Whether one more optional link may be admitted: fewer than <paramref name="maxLinks"/> paid in the window. A cap or window of 0 or less = no cap.</summary>
		public bool Admits(int tick, int maxLinks, int windowTicks) =>
			maxLinks <= 0 || windowTicks <= 0 || InWindow(tick, windowTicks) < maxLinks;
	}
}
