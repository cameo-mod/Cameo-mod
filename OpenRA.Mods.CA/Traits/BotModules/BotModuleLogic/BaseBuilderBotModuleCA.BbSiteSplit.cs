#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
namespace OpenRA.Mods.CA.Traits
{
	// PERF-SITE-SPLIT-01 (DEV only, record only): how much of a site search is the scan for legal cells and how much the front/back ranking of them.
	// A second, separate clock: the step times of BB-SWEEP-SPLIT-01 keep their meaning, and these times lie inside them.
	internal enum BbSitePart
	{
		None,
		Scan,
		Rank
	}

	internal readonly ref struct BbSiteScope
	{
		readonly BbSpikeVisitProbe probe;
		readonly BbSitePart previous;

		BbSiteScope(BbSpikeVisitProbe probe, BbSitePart previous)
		{
			this.probe = probe;
			this.previous = previous;
		}

		internal static BbSiteScope Open(BbSpikeVisitProbe probe, BbSitePart part) =>
			probe != null && probe.EnterSite(part, out var previous) ? new BbSiteScope(probe, previous) : default;

		public void Dispose() => probe?.LeaveSite(previous);
	}

	internal sealed partial class BbSpikeVisitProbe
	{
		BbSitePart sitePart;
		long siteStart;

		internal bool EnterSite(BbSitePart part, out BbSitePart previous)
		{
			previous = sitePart;
			if (openQueue < 0)
				return false;

			AccumulateSite(DevCheckClock.Now());
			sitePart = part;
			if (part == BbSitePart.Scan)
			{
				queueTimes[openQueue].SiteScans++;
				PlaceScanStarted();
			}

			return true;
		}

		internal void LeaveSite(BbSitePart previous)
		{
			if (openQueue < 0)
				return;

			AccumulateSite(DevCheckClock.Now());
			sitePart = previous;
		}

		// The scan runs while the arguments of the ranking call are built, so a scan inside a rank scope is taken out of the rank time.
		void AccumulateSite(long now)
		{
			ref var queue = ref queueTimes[openQueue];
			if (sitePart == BbSitePart.Scan)
			{
				queue.SiteScanTicks += now - siteStart;
				PlaceScanTime(now - siteStart, queue.SiteScans);
			}
			else if (sitePart == BbSitePart.Rank)
				queue.SiteRankTicks += now - siteStart;

			siteStart = now;
		}

		internal void SiteCells(int walked, int legal)
		{
			if (openQueue < 0)
				return;

			ref var queue = ref queueTimes[openQueue];
			queue.SiteCells += walked;
			queue.SiteLegal += legal;
		}

		internal (long ScanTicks, long RankTicks, int Scans, int Cells, int Legal) SiteOf(int index)
		{
			var queue = queueTimes[index];
			return (queue.SiteScanTicks, queue.SiteRankTicks, queue.SiteScans, queue.SiteCells, queue.SiteLegal);
		}
	}
}
#endif
