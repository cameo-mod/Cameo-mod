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

using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Module load test: proves OpenRA.Mods.Generals.dll is loaded from the Generals content pack's Assemblies line. Logs once.")]
	public class GeneralsModuleProbeInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new GeneralsModuleProbe(); }
	}

	public class GeneralsModuleProbe : IWorldLoaded
	{
		void IWorldLoaded.WorldLoaded(World w, OpenRA.Graphics.WorldRenderer wr)
		{
			Log.Write("debug", "GeneralsModuleProbe: OpenRA.Mods.Generals.dll is loaded");
		}
	}
}
