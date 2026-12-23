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

namespace OpenRA.Mods.CA.Traits
{
	public enum PushJoin { Join, NoBlob, BelowGroup, BelowWaveMin, RouteUnsafe }

	/// <summary>
	/// PUSH-REINFORCE-01 (USER game 12-22: a running push with a 25,400 to 1,400 lead got no reinforcements, 8 idle units stayed home below the 12-unit bar).
	/// While a pushed order still has a living blob, the idle units may join it below the bar for STARTING a wave, when the blob and the group together are a
	/// WAVE-MIN wave and the way to the blob is safe. The bar for starting a wave is not touched: with no blob left, a new wave needs the full bar.
	/// Pure rules; the module does the reading and the orders.
	/// </summary>
	public static class PushReinforceCA
	{
		public const string MinUnitsKnob = "push.reinforce_min_units";

		// Fixed guards, not behaviour numbers: the spacing of the route samples in cells, and the part of the way (from home) judged with the group's value alone.
		public const int SampleStep = 4;
		public const int AlonePercent = 75;

		/// <summary><paramref name="routeSafe"/> is asked last and only when everything else allows the join (it is the only costly part).</summary>
		public static PushJoin Decide(int units, long value, int blobUnits, long blobValue, int minUnits, bool waveMinLimits, int waveMinUnits, int waveMinValue,
			Func<bool> routeSafe)
		{
			if (blobUnits <= 0)
				return PushJoin.NoBlob;

			if (units < Math.Max(1, minUnits))
				return PushJoin.BelowGroup;

			if (waveMinLimits && !WaveMinCA.Passes(units + blobUnits, value + blobValue, waveMinUnits, waveMinValue))
				return PushJoin.BelowWaveMin;

			return routeSafe() ? PushJoin.Join : PushJoin.RouteUnsafe;
		}

		/// <summary>The cells of the straight way from <paramref name="from"/> to <paramref name="to"/>, every <see cref="SampleStep"/> cells, always with the last one.</summary>
		public static void LineCells(CPos from, CPos to, List<CPos> cells)
		{
			cells.Clear();
			var dx = to.X - from.X;
			var dy = to.Y - from.Y;
			var steps = Math.Max(Math.Abs(dx), Math.Abs(dy)) / SampleStep;
			for (var i = 1; i < steps; i++)
				cells.Add(new CPos(from.X + dx * i / steps, from.Y + dy * i / steps));

			cells.Add(to);
		}

		/// <summary>
		/// The way is safe when every sampled cell passes the risk gate: the first part of the way with the group's own value (it walks there alone), the
		/// rest with the value of group and blob together (there it has joined). <paramref name="passes"/>: cell, attacker value.
		/// </summary>
		public static bool RouteSafe(IReadOnlyList<CPos> cells, long groupValue, long blobValue, Func<CPos, int, bool> passes)
		{
			var alone = cells.Count * AlonePercent / 100;
			for (var i = 0; i < cells.Count; i++)
			{
				var value = i < alone ? groupValue : groupValue + blobValue;
				if (!passes(cells[i], (int)Math.Min(int.MaxValue, value)))
					return false;
			}

			return true;
		}

		public static string Reason(PushJoin join) => join switch
		{
			PushJoin.Join => "join",
			PushJoin.NoBlob => "no_blob",
			PushJoin.BelowGroup => "below_group",
			PushJoin.BelowWaveMin => "below_wave_min_with_blob",
			_ => "route_unsafe",
		};
	}

	// Row off = a pushed order takes the pool only as a full WAVE-MIN group and the guard lends only before the push, as in build 2.
	public static partial class AblationIds
	{
		public const string PushReinforce01 = "push_reinforce_01";
	}
}
