#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is made available under the GNU General Public License
 * version 3 or any later version. See COPYING for details.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Diagnostics;

namespace OpenRA.Mods.CA
{
	/// <summary>PERF-UB-SHARED-LISTS-02: a clock that stands still between Pause and Resume. World-free, so the tests can drive it.</summary>
	public sealed class PausedClock(Func<long> raw)
	{
		long paused;
		long pausedAt;
		int depth;

		public long Now() => (depth > 0 ? pausedAt : raw()) - paused;

		public void Pause()
		{
			if (depth++ == 0)
				pausedAt = raw();
		}

		public void Resume()
		{
			if (--depth == 0)
				paused += raw() - pausedAt;
		}
	}

	/// <summary>
	/// PERF-UB-SHARED-LISTS-02 (DEV only, record only): the clock of the module timers and their 5 ms rows. It stands still while a DEV parity check runs,
	/// so a check never counts as time of the module it checks. Both ends of a time span must come from this clock. Simulation thread only.
	/// </summary>
	public static class DevCheckClock
	{
		static readonly PausedClock Clock = new(Stopwatch.GetTimestamp);

		public static long Now() => Clock.Now();

		/// <summary>Open with <c>using</c> around the check itself, never around work that the release build also does.</summary>
		public static Scope Check()
		{
			Clock.Pause();
			return default;
		}

		public readonly ref struct Scope
		{
			public void Dispose() => Clock.Resume();
		}
	}
}
#endif
