#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// TIB-STEP-OFF-01 (Orchestrator 12-22, build 4): an idle unit that the ground under it hurts (Tiberium) moves to the nearest cell that does not.
	// Row off = it stands there until something else moves it, as before.
	public static partial class AblationIds
	{
		public const string TerrainStepOff01 = "terrain_step_off_01";
	}
}
