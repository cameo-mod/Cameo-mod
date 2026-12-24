// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Diagnostics;

namespace OpenRA.Mods.Cameo.Traits
{
	internal readonly record struct LearnProcessDev(int? Id, long? StartUtcTicks)
	{
		static readonly Lazy<LearnProcessDev> ProcessInfo = new(() => Read(() =>
		{
			using var process = Process.GetCurrentProcess();
			return (process.Id, process.StartTime.ToUniversalTime().Ticks);
		}));

		internal static LearnProcessDev Current => ProcessInfo.Value;

		internal static LearnProcessDev Read(Func<(int Id, long Start)> read)
		{
			try
			{
				var (id, ticks) = read();
				return id > 0 && ticks > 0 ? new LearnProcessDev(id, ticks) : default;
			}
			catch (Exception) { return default; }
		}

		// One whole match batch and at most one whole exposure batch per game.
		internal static (long? Errors, long? Discards) Counts(bool observed, long faults, int dropped,
			AiLogStreamSnapshot m, AiLogStreamSnapshot e, int seats, int exposures)
		{
			if (!observed || dropped < 0 || faults < 0)
				return default;

			var lostMatches = m.Failed + m.Refused;
			var lostExposures = e.Failed + e.Refused;
			var errors = faults + lostMatches + lostExposures + dropped;
			if (m.Attempted != 1 || e.Attempted != (exposures == 0 ? 0 : 1))
				return (errors, null);

			return (errors, dropped + lostMatches * seats + lostExposures * exposures);
		}
	}
}
