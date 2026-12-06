#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Text;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BDL-COMPLETE-01: change-only "why" records for one question of one module (for example "attack" of the squad manager).
	/// A decision line is written when the reason changes, or again after <see cref="BotDecisionLogSchema.StatePeriodTicks"/> ticks
	/// with the same reason, so a reason that holds for a whole game costs one line per 300 ticks. Every call is counted; the counts
	/// since the last state dump go into the module's state record. Observation only. Callers check the sink first, so a
	/// disabled log costs one bool test at the call site.
	/// </summary>
	public sealed class BotDecisionReasonTracker
	{
		readonly string topic;
		readonly Dictionary<string, int> counts = new();
		string lastReason;
		int lastTick = int.MinValue;

		public BotDecisionReasonTracker(string topic)
		{
			this.topic = topic;
		}

		public string LastReason => lastReason;

		/// <summary>
		/// Counts the reason and returns a started decision line when one is due (the caller adds its inputs and commits it); else null.
		/// <paramref name="forceEmit"/> = a line for every call (BDL-ALL-01: each unit pick is its own event, not a held state).
		/// </summary>
		public BotDecisionLine Note(int tick, string module, int seat, string reason, bool forceEmit = false)
		{
			counts.TryGetValue(reason, out var n);
			counts[reason] = n + 1;
			if (!forceEmit && reason == lastReason && tick - lastTick < BotDecisionLogSchema.StatePeriodTicks)
				return null;

			lastReason = reason;
			lastTick = tick;
			return BotDecisionLine.Begin("decision", tick, module)
				.Int("seat", seat)
				.Str("topic", topic)
				.Str("reason", reason);
		}

		/// <summary>
		/// Adds "&lt;topic&gt;_last", "&lt;topic&gt;_last_tick" (BDL-ALL-02: when that reason was last written, -1 = never; the row's "t" is the
		/// dump tick, not the sample tick) and "&lt;topic&gt;_counts" ("reason=n;...", sorted) to a state line and resets the counts.
		/// </summary>
		public BotDecisionLine Describe(BotDecisionLine line)
		{
			var keys = new List<string>(counts.Keys);
			keys.Sort(System.StringComparer.Ordinal);
			var text = new StringBuilder();
			foreach (var k in keys)
			{
				if (text.Length > 0)
					text.Append(';');
				text.Append(k).Append('=').Append(counts[k]);
			}

			counts.Clear();
			return line.Str(topic + "_last", lastReason).Int(topic + "_last_tick", lastReason == null ? -1 : lastTick).Str(topic + "_counts", text.ToString());
		}
	}
}
