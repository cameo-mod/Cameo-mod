#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// TECH-CONTEST-01 (c) marker (design 97587070; Sonnet PASS e2cc3829, condition 1). A pure information trait: no tick,
	/// no notifications, no condition, no dependencies. It is inherited from ^TechBuilding only, so the tech-site family is
	/// read from the static rules. Ancestry is not kept at runtime, and Capturable Types: tech is also on infantry.
	/// </summary>
	public sealed class TechSiteMarkerInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new TechSiteMarker();
	}

	public sealed class TechSiteMarker { }
}
