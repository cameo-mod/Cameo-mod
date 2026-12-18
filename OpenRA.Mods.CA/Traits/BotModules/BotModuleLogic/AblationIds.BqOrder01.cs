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
	// BQ-ORDER-01 (USER 12-18; row bq_order_01): a wanted production building goes ahead of the crawl link in the Building queue. Row off = the planner order as it was.
	public static partial class AblationIds
	{
		public const string BqOrder01 = "bq_order_01";
	}
}
