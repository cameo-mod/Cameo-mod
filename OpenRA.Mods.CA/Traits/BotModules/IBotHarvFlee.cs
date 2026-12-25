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

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Armed mobile enemies this bot remembers near a place and can see now (HARV-HIT-FAR-GUARD-01: the earlier start of a flight).</summary>
	public interface IBotSeenThreatProvider
	{
		void SeenArmedUnits(Func<CPos, bool> near, List<Actor> into);
	}

	/// <summary>The guard squads' units, read by a fleeing harvester looking for cover.</summary>
	public interface IBotGuardUnits
	{
		void GuardUnits(List<Actor> into);
	}
}
