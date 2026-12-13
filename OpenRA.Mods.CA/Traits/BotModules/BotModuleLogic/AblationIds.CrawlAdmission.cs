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
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S3, D5 CONTESTED-FRONT ADMISSION (the NW 1v1: every gate admitted on a narrow input).
	public static partial class AblationIds
	{
		// D5 (iv). CrawlCoverAim off = the MIDDLE-01 parity exemption reads the own defence cover at the frontier, as on master: a tower at the crawl's own head exempts the next link.
		public const string CrawlCoverAim = "crawl_cover_aim";

		// D5 (ii). CrawlAdmissionCorridor off = the contested-front gate reads the remembered threat at the frontier and at the aim only, as on master.
		public const string CrawlAdmissionCorridor = "crawl_admission_corridor";

		// D5 "one link per admission". CrawlAdmissionEachLink off = a queue that holds the claim may order a second link under the same plan's admission, as on master.
		public const string CrawlAdmissionEachLink = "crawl_admission_each_link";
	}
}
