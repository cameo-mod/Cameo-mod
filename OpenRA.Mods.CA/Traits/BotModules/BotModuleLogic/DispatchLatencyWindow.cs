#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>One window of one issuer: the number of orders dispatched in it, the largest enqueue-to-dispatch latency, and the p95 (nearest rank).</summary>
	public readonly record struct DispatchLatencyRow(string Issuer, int Count, int Max, int P95);

	/// <summary>
	/// M2-c step 2 (proof 04 R5): DEV-only enqueue-to-dispatch latency per issuing module, in world ticks. It sizes the drain plus deferral
	/// window of the unit leases (the open lease-duration question). Pure: the caller observes each dispatched order and closes the window.
	/// Nothing here influences a decision; the counter is read only by the DEV log.
	/// </summary>
	public sealed class DispatchLatencyWindow
	{
		readonly Dictionary<string, List<int>> samples = new();

		/// <summary>One dispatched order of <paramref name="issuer"/> that waited <paramref name="latencyTicks"/> ticks in the queue.</summary>
		public void Observe(string issuer, int latencyTicks)
		{
			if (latencyTicks < 0)
				return;

			var key = issuer ?? "?";
			if (!samples.TryGetValue(key, out var list))
			{
				list = new List<int>();
				samples[key] = list;
			}

			list.Add(latencyTicks);
		}

		/// <summary>Appends one row per issuer seen in the window to <paramref name="into"/>, then clears the window.</summary>
		public int Close(List<DispatchLatencyRow> into)
		{
			var appended = 0;
			foreach (var kv in samples)
			{
				var list = kv.Value;
				if (list.Count == 0)
					continue;

				list.Sort();
				var max = list[list.Count - 1];
				var rank = (int)Math.Ceiling(0.95 * list.Count) - 1;
				into.Add(new DispatchLatencyRow(kv.Key, list.Count, max, list[Math.Max(0, rank)]));
				appended++;
			}

			// Drop the lists themselves: a retained empty list is what made a second close index an empty window.
			samples.Clear();
			return appended;
		}
	}
}
