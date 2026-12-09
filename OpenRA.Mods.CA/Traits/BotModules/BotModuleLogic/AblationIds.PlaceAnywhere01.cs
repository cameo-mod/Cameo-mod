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
	// PLACE-ANYWHERE-01 (playtest 12-09): a READY building is placed at any legal cell of our buildable area; the front/back hold never vetoes and the saturation cancel needs a whole-area search with no legal cell.
	// Row off = the front/back hold, the base-radius search and the saturation cancel as before.
	public static partial class AblationIds
	{
		public const string PlaceAnywhere01 = "place_anywhere_01";
	}
}
