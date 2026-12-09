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
	// PLACE-ANYWHERE-02 (ChatGPT S10 review, R_CHATGPT_S10_FABLE_01 A1/A2 + triage row 3): the whole-area search covers the engine's own placement domain.
	// Row off = PLACE-ANYWHERE-01 as it was: own providers only, no map rectangle, a finished pass is final.
	public static partial class AblationIds
	{
		public const string PlaceAnywhere02 = "place_anywhere_02";
	}
}
