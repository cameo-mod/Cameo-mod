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

namespace OpenRA.Mods.CA.Traits
{
	// CRAWL-LINK-01 (PLAYTEST_20261210_6V6_BEHAV_RCA_01 A: 275 of 447 crawl links of the 12-10 6v6 were placed at a base cell and advanced nothing; every link was the cheapest power plant).
	public static partial class AblationIds
	{
		// F1 (switch CrawlLinkProbeVeto). Off = K1: a link the probe proved exhausted still starts when nothing else is feasible, and is placed at a base cell.
		public const string CrawlLinkProbeVeto = "crawl_link_probe_veto";

		// F2 (switch CrawlLinkCommitment; S21_RULING_01 ruling 6). Off = only the TF-1 per-target allowance bounds the links, and it opens a fresh episode for every new target field.
		public const string CrawlLinkCommitment = "crawl_link_commitment";

		// F3 (switch CrawlLinkInReach). Off = a link is wanted while the field's hops (measured to its centre) stay above 0, also when the frontier already touches the field's edge.
		public const string CrawlLinkInReach = "crawl_link_in_reach";

		// F5 (switch CrawlLinkRouteProgress; S21_RULING_01 ruling 6). Off = a moved route aim only re-baselines TF-1: a detour around a cliff never counts as progress.
		public const string CrawlLinkRouteProgress = "crawl_link_route_progress";
	}
}
