#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// SITE-RELEASE-01: only the existing certified queue-manager order starts the siteless requeue cooldown.
	public partial class BaseBuilderQueueManagerCA
	{
		readonly Dictionary<string, int> sitelessReleaseUntil = new();

		internal void NoteCertifiedSitelessRelease(string item, int window) =>
			sitelessReleaseUntil[item] = world.WorldTick + window;

		bool SitelessReleaseBanned(string name) =>
			sitelessReleaseUntil.TryGetValue(name, out var until) && world.WorldTick < until;
	}
}
