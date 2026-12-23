#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// FIELD-ORDER-VALUE-01.
	public static partial class AblationIds
	{
		// The refinery claim order ranks unserved fields by expected income and counts the zones of one resource patch as one field (Info FieldOrderValue).
		// Off = nearest first and one field per zone, unchanged.
		public const string FieldOrderValue01 = "field_order_value_01";

		// Stage S2a: the crawl ranks a field by its resource cells times the value of the resource on them (Info FieldOrderCrawlValue). Off = cells only, unchanged.
		public const string FieldOrderCrawl01 = "field_order_crawl_01";
	}
}
