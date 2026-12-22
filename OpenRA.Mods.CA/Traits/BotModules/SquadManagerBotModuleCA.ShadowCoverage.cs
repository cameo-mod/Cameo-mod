#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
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
	public partial class SquadManagerBotModuleCA
	{
		// Observer only: this distinguishes response-owned members without annotating issue sites.
		public bool ShadowHasActiveFireResponse(Actor unit) => FireUnitsOwn(unit);

		public bool ShadowIsNaval(Actor unit) => IsNavalUnit(unit);
	}
}
#endif
