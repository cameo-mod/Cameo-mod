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
	// CRAWL-FIX-E X1 TEAM PARITY. CrawlParityTeam off = the crawl's army-parity gate (e) compares the own army alone with every enemy's remembered army (a 6v6 reads 1 army against 6).
	public static partial class AblationIds
	{
		public const string CrawlParityTeam = "crawl_parity_team";
	}
}
