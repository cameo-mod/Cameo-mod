#if CAMEO_DEV_LOGGING
using System;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.CA.Traits
{
	// Snapshot once during world construction. Never use a process-wide current-world flag:
	// a shellmap and a match can coexist and a saved change applies to the next world.
	public sealed class CameoTelemetry
	{
		static readonly ConditionalWeakTable<World, CameoTelemetry> Worlds = new();
		readonly bool enabled;

		CameoTelemetry(bool enabled) { this.enabled = enabled; }

		public static void Capture(World world, Func<bool> read)
		{
			lock (Worlds)
				if (!Worlds.TryGetValue(world, out _))
					Worlds.Add(world, new CameoTelemetry(read()));
		}

		public static bool Enabled(World world) =>
			world != null && Worlds.TryGetValue(world, out var value) && value.enabled;
	}
}
#endif
