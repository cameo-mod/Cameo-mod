#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// C1 contest ramp (design 02 section 3.1). The minimum contest squad grows with game time, piecewise linear through three learned points
	/// (contest.t1..t3_ticks, contest.u1..u3_units), flat before point 1 and after point 3. The unit points are written at the Hard line: the
	/// tier scales them by its WaveMinUnits over the Hard WaveMinUnits (passed by the caller, so a tier retune cannot silently de-scale the ramp).
	/// The value floor is units x WaveMinValue / WaveMinUnits. A tier with bar 0 has no contest order. Pure: integer maths, no RNG, no state, and no
	/// priors of its own: the caller passes the resolved (learned) values, whose priors are the registered ones (learnables.yaml).
	/// </summary>
	public static class ContestRampCA
	{
		/// <summary>The three learned points and the unit points at each of them.</summary>
		public readonly record struct Ramp(int T1, int T2, int T3, int U1, int U2, int U3);

		/// <summary>The units the ramp asks at this tick, before the tier scale: point 1's units before point 1, point 3's after point 3, linear between.</summary>
		public static int UnitsAt(Ramp ramp, int now)
		{
			if (now <= ramp.T1)
				return ramp.U1;

			if (now >= ramp.T3)
				return ramp.U3;

			return now <= ramp.T2
				? Lerp(ramp.U1, ramp.U2, now - ramp.T1, ramp.T2 - ramp.T1)
				: Lerp(ramp.U2, ramp.U3, now - ramp.T2, ramp.T3 - ramp.T2);
		}

		/// <summary>
		/// The ramp's units scaled to a tier: units x tierWaveMinUnits / hardWaveMinUnits, rounded half up. A tier with bar 0 (or less), or a Hard bar
		/// that is not positive, has no contest order: 0.
		/// </summary>
		public static int TierUnits(int units, int tierWaveMinUnits, int hardWaveMinUnits)
		{
			if (tierWaveMinUnits <= 0 || hardWaveMinUnits <= 0)
				return 0;

			return (int)(((long)System.Math.Max(0, units) * tierWaveMinUnits + hardWaveMinUnits / 2) / hardWaveMinUnits);
		}

		/// <summary>The value floor for the tier units: tierUnits x WaveMinValue / WaveMinUnits. A tier with bar 0 has no floor: 0.</summary>
		public static long ValueFloor(int tierUnits, int tierWaveMinUnits, int tierWaveMinValue)
		{
			if (tierWaveMinUnits <= 0)
				return 0;

			return (long)System.Math.Max(0, tierUnits) * System.Math.Max(0, tierWaveMinValue) / tierWaveMinUnits;
		}

		// Integer interpolation from a to b over num/den of the span; a degenerate span (den <= 0) reads the end point.
		static int Lerp(int a, int b, int num, int den)
		{
			if (den <= 0)
				return b;

			return a + (int)((long)(b - a) * num / den);
		}
	}
}
