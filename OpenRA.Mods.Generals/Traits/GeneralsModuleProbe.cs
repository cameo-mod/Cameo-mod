#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project).
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("G10 module load test (2026-11-30): proves OpenRA.Mods.Generals.dll is loaded from the Generals content pack's Assemblies line. Logs once.")]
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
