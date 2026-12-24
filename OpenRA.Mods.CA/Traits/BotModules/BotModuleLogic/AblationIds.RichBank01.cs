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
	// RICH-BANK-01 (build 4 game 11: about 19,000 credits unspent, one war factory held by an MCV, a further refinery took the yard).
	// Row off = S2 offers the refinery of the zone demand first and an idle queue of any type keeps S8 behind it, as before.
	public static partial class AblationIds
	{
		public const string RichBank01 = "rich_bank_production_01";

		// RICH-BANK-BEFORE-TECH-01 off = the tech turn takes a free yard before a rich bank's production building is asked.
		public const string RichBankBeforeTech01 = "rich_bank_before_tech_01";
	}
}
