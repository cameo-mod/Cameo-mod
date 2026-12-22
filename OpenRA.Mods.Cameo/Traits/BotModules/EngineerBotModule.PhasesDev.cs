#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModule
	{
		readonly BotVisitPhasesDev engPhases = new();
		long engPhaseStart;
		int engPhaseRows;

		void EndEngineerPhases()
		{
			var end = System.Diagnostics.Stopwatch.GetTimestamp();
			var total = BotVisitPhasesDev.Us(end - engPhaseStart);
			if (total < 5000 || world.WorldTick <= 10 || engPhaseRows >= 400 || !CameoTelemetry.Enabled(world))
				return;

			engPhaseRows++;
			var parts = new System.Text.StringBuilder();
			engPhases.Append(parts, end);
			Log.Write("debug", $"ENG-PERF-04 seat={player.InternalName} tick={world.WorldTick} total_us={total}{parts}");
		}
	}
}
#endif
