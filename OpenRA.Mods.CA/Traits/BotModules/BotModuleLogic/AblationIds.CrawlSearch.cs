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
	// CR-013 (ChatGPT review 02, Orchestrator 11-29: the probable NW crawl killer). Owner: Frontrunner. Off = the single-candidate search of master 4f81a1c7.
	public static partial class AblationIds
	{
		// Needs crawl_advance_only. The forward test (the footprint of the RESOLVED placement variant strictly closer to the aim than the own buildable-area frontier) runs inside the candidate search:
		// the search walks the legal cells in the deterministic distance-to-aim order until one advances (bounded), instead of testing only the first legal cell on the nominal footprint. The
		// crawl target is parked only when no legal cell advances.
		public const string CrawlAdvanceSearch = "crawl_advance_search";
	}
}
