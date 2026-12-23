#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModule
	{
		readonly BotVisitPhasesDev engPhases = new();
		long engPhaseStart;
		int engPhaseRows;
		long engDropScanTicks; // ENG-CAPTURE-PERF-01: the drop visit's own scan time and the number of provider tries, printed with the row
		int engDropTries;

		void EndEngineerPhases()
		{
			var end = OpenRA.Mods.CA.DevCheckClock.Now();
			var total = BotVisitPhasesDev.Us(end - engPhaseStart);
			if (total < 5000 || world.WorldTick <= 10 || engPhaseRows >= 400 || !CameoTelemetry.Enabled(world))
				return;

			engPhaseRows++;
			var parts = new System.Text.StringBuilder();
			engPhases.Append(parts, end);
			Log.Write("debug", $"ENG-PERF-04 seat={player.InternalName} tick={world.WorldTick} total_us={total}{parts} drop_scan_us={BotVisitPhasesDev.Us(engDropScanTicks)} drop_tries={engDropTries}");
		}
	}
}
#endif
