// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Diagnostics;
using System.Linq;
using OpenRA.Mods.Cameo.Dev;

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

		static string LowerHexOrNull(string s, int length) =>
			s?.Length == length && s.All(c => char.IsAsciiDigit(c) || (c >= 'a' && c <= 'f')) ? s : null;

		// LEARN-LOAD-RECORD-01: the field names are the checker's contract. Values pass through as the end record holds them; a launch ID that is not 32 lower-case
		// hex, or a build value that is not a digest, is null.
		internal static object LoadRecord(LearnProcessDev process, string launch, string uid, string session, long? loadSeq, bool? naval, string build) => new
		{
			version = 1, launch_id = LowerHexOrNull(launch, 32), game_uid = uid, session_id = session, load_seq = loadSeq, naval_basis = naval,
			process_id = process.Id, process_start_utc_ticks = process.StartUtcTicks,
			build_sha256 = LowerHexOrNull(build, 64),
			feature_version = LearnAllExposure.FeatureContractVersion, feature_sha256 = LearnAllExposure.FeatureContractHash
		};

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
