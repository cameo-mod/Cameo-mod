#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7, row crawl_admission), log only: the pure parts of the row that shows what the contested-front gates of one crawl plan read and what they
	/// decided, next to the inputs design D5 will read instead (the threat along the whole route, the defence cover at the aim). Nothing here decides anything.
	/// </summary>
	public static class CrawlAdmission
	{
		public const string Admit = "admit";
		public const string Refuse = "refuse";
		public const string BypassPower = "bypass_power";
		public const string GateOff = "gate_off";

		public const string None = "none";
		public const string Farmed = "farmed";
		public const string Parity = "parity";
		public const string Unscouted = "unscouted";
		public const string Uncovered = "uncovered";
		public const string Contested = "contested";
		public const string Other = "other";

		/// <summary>Log budget (not a behaviour value): at most this many route nodes are sampled for the corridor threat of one row.</summary>
		public const int SampleNodes = 8;

		/// <summary>Log cadence (not a behaviour value): a row on every change of its key, else every this many ticks.</summary>
		public const int RepeatTicks = 750;

		/// <summary>The row's verdict. The gate is off = gate_off; mandatory power with a refusing gate = bypass_power (the link is wanted anyway); else what the gate said.</summary>
		public static string Verdict(bool gateOn, bool gateAdmits, bool mandatoryPower) =>
			!gateOn ? GateOff : gateAdmits ? Admit : mandatoryPower ? BypassPower : Refuse;

		/// <summary>The gate that refused, from the refusal text the safety gate keeps (null or empty = none).</summary>
		public static string Deciding(string refusal)
		{
			if (string.IsNullOrEmpty(refusal))
				return None;

			if (refusal.StartsWith("route farmed", StringComparison.Ordinal))
				return Farmed;

			if (refusal.StartsWith("army parity", StringComparison.Ordinal))
				return Parity;

			if (refusal.StartsWith("aim unscouted", StringComparison.Ordinal))
				return Unscouted;

			if (refusal.StartsWith("front uncovered", StringComparison.Ordinal))
				return Uncovered;

			return refusal.StartsWith("front contested", StringComparison.Ordinal) ? Contested : Other;
		}

		/// <summary>
		/// The index of sample <paramref name="k"/> of <paramref name="samples"/> on the route nodes from <paramref name="from"/> to the last one, spread evenly with both ends included.
		/// -1 = there is no such sample.
		/// </summary>
		public static int SampleIndex(int from, int count, int samples, int k)
		{
			if (count <= 0 || samples <= 0 || k < 0 || k >= samples)
				return -1;

			from = Math.Clamp(from, 0, count - 1);
			var span = count - 1 - from;
			if (span == 0 || samples == 1)
				return k == 0 ? from : -1;

			var n = Math.Min(samples, span + 1);
			return k >= n ? -1 : from + (int)((long)span * k / (n - 1));
		}

		/// <summary>A row is due on a change of the key (field, verdict, deciding gate), else every <see cref="RepeatTicks"/>.</summary>
		public static bool RowDue(string lastKey, int lastTick, string key, int tick) =>
			key != lastKey || tick - lastTick >= RepeatTicks;
	}
}
