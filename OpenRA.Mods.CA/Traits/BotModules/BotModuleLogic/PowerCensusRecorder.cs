#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// POWER-CENSUS-TIMING-02: the counters of one RefreshHardFloorCensus timer. Pure: it reads no clock and writes no log. The DEV wrapper
	/// reads the clock and passes whole microseconds and the tick in. A release build never creates an instance.
	/// Ticks 0-10 are never measured. A measured call with telemetry off counts as unmeasured and never as a spike. The line cap counts
	/// emitted lines only, after the telemetry check, so OFF spikes cannot use it up.
	/// </summary>
	public sealed class PowerCensusRecorder
	{
		public const long ThresholdUs = 5000;
		public const int FirstTick = 10;
		public const int LineCap = 400;

		public long Calls { get; private set; }
		public long Unmeasured { get; private set; }
		public long MaxUs { get; private set; }
		public long Spikes { get; private set; }
		public int Emitted { get; private set; }
		public bool CapHit { get; private set; }

		// Whole microseconds, truncated toward zero: 4999.9 us reads as 4999.
		public static long ToMicroseconds(long ticks, long frequency) => ticks * 1000000 / frequency;

		// True when this call writes one PWR-CENSUS-01 line.
		public bool Record(long totalUs, int tick, bool telemetryOn)
		{
			if (tick <= FirstTick)
				return false;

			if (!telemetryOn)
			{
				Unmeasured++;
				return false;
			}

			Calls++;
			if (totalUs > MaxUs)
				MaxUs = totalUs;

			if (totalUs < ThresholdUs)
				return false;

			Spikes++;
			if (Emitted >= LineCap)
			{
				CapHit = true;
				return false;
			}

			Emitted++;
			return true;
		}

		public string SummaryLine(string game, int player) =>
			$"PWR-CENSUS-01-SUMMARY player={player} game={game} calls={Calls} unmeasured={Unmeasured} max_us={MaxUs} spikes={Spikes} emitted={Emitted} cap_hit={(CapHit ? 1 : 0)}";
	}
}
