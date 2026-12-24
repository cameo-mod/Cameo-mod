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

		// ENG-DROP-SPLIT-01: where a drop visit's time goes. One part is open at a time, so the parts add up to the drop time; time in no named part is "rest".
		// The searches are the path finder's own count (MoveSearchMetrics). It is open from the first provider call of a visit to the end of that visit and
		// leaves one move_search row with activity=0 in sim_agg.log. The capture hand-off can open a separate synchronous scope after the drop visit.
		enum DropPart { Rest, Recheck, Scan, Filter, Area, Plan, Ready, Commit }
		const int DropParts = 8;
		static readonly string[] DropPartNames = ["rest", "recheck", "scan", "filter", "area", "plan", "ready", "commit"];
		readonly long[] dropPartTicks = new long[DropParts];
		readonly int[] dropPartVisits = new int[DropParts];
		readonly int[] dropPartSearches = new int[DropParts];
		readonly int[] dropPartCells = new int[DropParts];
		DropPart dropPart;
		long dropPartStart;
		bool dropSplitOn;
		bool dropSearchesOpen;
		int dropSearchMark;
		int dropCellMark;
		int engDropPool;
		int engDropSplitRows;

		void BeginDropSplit()
		{
			System.Array.Clear(dropPartTicks);
			System.Array.Clear(dropPartVisits);
			System.Array.Clear(dropPartSearches);
			System.Array.Clear(dropPartCells);
			engDropPool = 0;
			dropPart = DropPart.Rest;
			dropSplitOn = true;
			dropPartStart = OpenRA.Mods.CA.DevCheckClock.Now();
		}

		// Closes the open part and opens the next one. Always false, so it can stand inside a condition without changing it.
		bool DropMark(DropPart next)
		{
			if (!dropSplitOn)
				return false;

			var now = OpenRA.Mods.CA.DevCheckClock.Now();
			dropPartTicks[(int)dropPart] += now - dropPartStart;
			if (dropSearchesOpen)
			{
				var searches = OpenRA.Support.MoveSearchMetrics.Current.Queries;
				var cells = OpenRA.Support.MoveSearchMetrics.Current.Expanded;
				dropPartSearches[(int)dropPart] += searches - dropSearchMark;
				dropPartCells[(int)dropPart] += cells - dropCellMark;
				dropSearchMark = searches;
				dropCellMark = cells;
			}
			else if (next >= DropPart.Plan)
			{
				OpenRA.Support.MoveSearchMetrics.Begin(player.PlayerActor, 0, 0, OpenRA.Support.MoveSearchMetrics.Cause.Initial, -1);
				dropSearchesOpen = true;
				dropSearchMark = dropCellMark = 0;
			}

			dropPart = next;
			dropPartVisits[(int)next]++;
			dropPartStart = now;
			return false;
		}

		static long CaptureClock() => OpenRA.Mods.CA.DevCheckClock.Now();

		void CloseDropSplit()
		{
			DropMark(DropPart.Rest);
			dropSplitOn = false;
			if (dropSearchesOpen)
			{
				OpenRA.Support.MoveSearchMetrics.End();
				dropSearchesOpen = false;
			}
		}

		void EndDropSplit()
		{
			CloseDropSplit();
			var ticks = 0L;
			foreach (var part in dropPartTicks)
				ticks += part;

			var total = BotVisitPhasesDev.Us(ticks);
			if (total < 5000 || world.WorldTick <= 10 || engDropSplitRows >= 400 || !CameoTelemetry.Enabled(world))
				return;

			engDropSplitRows++;
			var parts = new System.Text.StringBuilder();
			for (var i = 0; i < DropParts; i++)
				parts.Append(' ').Append(DropPartNames[i]).Append("_us=").Append(BotVisitPhasesDev.Us(dropPartTicks[i]));

			for (var i = (int)DropPart.Plan; i < DropParts; i++)
				parts.Append(' ').Append(DropPartNames[i]).Append("_calls=").Append(dropPartVisits[i])
					.Append(' ').Append(DropPartNames[i]).Append("_searches=").Append(dropPartSearches[i])
					.Append(' ').Append(DropPartNames[i]).Append("_cells=").Append(dropPartCells[i]);

			Log.Write("debug", $"ENG-DROP-SPLIT-01 seat={player.InternalName} tick={world.WorldTick} drop_us={total}{parts} pool={engDropPool} tries={engDropTries}");
		}
	}
}
#endif
