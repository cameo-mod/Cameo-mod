#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// POWER-CENSUS-TIMING-04 (DEV only). The census wrapper times each call and passes the duration to PowerCensusRecorder.
	/// A decided spike becomes one JSON row in a pending list. The DEV world trait AiEconomyHealthCaptureDev drains that list
	/// into its own queued writer (the same batch and file as its economy rows) and counts each row the writer accepts.
	/// The summary row carries those accepted and refused counts, so the reader can check the file against them.
	/// </summary>
	public partial class BaseBuilderBotModuleCA
	{
#if CAMEO_DEV_LOGGING
		readonly PowerCensusRecorder powerCensus = new();
		readonly List<string> powerCensusPending = new();
		int powerCensusAccepted;
		int powerCensusRefused;

		string PowerCensusGameUid => world.LobbyInfo.GlobalSettings.GameUid;

		// Same key as AiMatchLogWriterDev.SeatKey (AiMatchLogWriterDev.cs:440-441): "seat_" + (index in world.Players + 1).
		string PowerCensusSeat => "seat_" + (Array.IndexOf(world.Players, player) + 1).ToString(CultureInfo.InvariantCulture);

		void PowerCensusTimingEnd(long start)
		{
			var totalUs = PowerCensusRecorder.ToMicroseconds(System.Diagnostics.Stopwatch.GetTimestamp() - start, System.Diagnostics.Stopwatch.Frequency);
			var tick = world.WorldTick;
			if (powerCensus.Record(totalUs, tick, OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world)))
				powerCensusPending.Add($"{{\"tag\":\"PWR-CENSUS-01\",\"kind\":\"spike\",\"game_uid\":\"{PowerCensusGameUid}\",\"seat\":\"{PowerCensusSeat}\",\"tick\":{tick},\"total_us\":{totalUs}}}");
		}

		// Sim thread, DEV world trait only. Hands each pending row to tryWrite. A row counts as accepted only when the writer took it.
		public void PowerCensusDrain(Func<string, bool> tryWrite)
		{
			foreach (var row in powerCensusPending)
			{
				if (tryWrite(row))
					powerCensusAccepted++;
				else
					powerCensusRefused++;
			}

			powerCensusPending.Clear();
		}

		// Call after PowerCensusDrain at game over. Counts are the rows this bot's census handed to the writer.
		public string PowerCensusSummaryRow()
		{
			var c = powerCensus;
			return $"{{\"tag\":\"PWR-CENSUS-01\",\"kind\":\"summary\",\"game_uid\":\"{PowerCensusGameUid}\",\"seat\":\"{PowerCensusSeat}\",\"calls\":{c.Calls},\"unmeasured\":{c.Unmeasured},\"max_us\":{c.MaxUs},\"spikes\":{c.Spikes},\"emitted_lines\":{powerCensusAccepted},\"refused_lines\":{powerCensusRefused},\"cap_hit\":{(c.CapHit ? 1 : 0)}}}";
		}
#endif
	}
}
