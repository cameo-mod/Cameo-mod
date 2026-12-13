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

using System;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// R3 (c): the one terminal result of a unit-pick opportunity (tick, seat, queue), from a fixed set. A queue's fill at a tick reports one of these; an emitted order
	/// wins over any hold or refusal of the same opportunity, otherwise the later result stands. Observation only (DEV rows); no production decision reads it.
	/// Wired here: emitted, rejected (every candidate refused), native_limit (headroom, capturer and aircraft caps), reserve_held (the cash and saturation holds),
	/// policy_filtered (the bot's own build rules), none_affordable, no_buildable, deferred (the queue depth covers the gap). Not yet wired (no call site reads them
	/// at the visit level): no_queue, queue_unavailable, no_demand. A fill that made no pick or refusal reads no_demand.
	/// </summary>
	public static class UnitPickTerminal
	{
		public const string NoQueue = "no_queue";
		public const string QueueUnavailable = "queue_unavailable";
		public const string NoBuildable = "no_buildable";
		public const string NativeLimit = "native_limit";
		public const string NoneAffordable = "none_affordable";
		public const string ReserveHeld = "reserve_held";
		public const string PolicyFiltered = "policy_filtered";
		public const string NoDemand = "no_demand";
		public const string Deferred = "deferred";
		public const string Emitted = "emitted";
		public const string Rejected = "rejected";

		/// <summary>The fixed result set, in the order of the brief.</summary>
		public static readonly string[] All =
		[
			NoQueue, QueueUnavailable, NoBuildable, NativeLimit, NoneAffordable, ReserveHeld, PolicyFiltered, NoDemand, Deferred, Emitted, Rejected,
		];

		public static bool IsTerminal(string result) => Array.IndexOf(All, result) >= 0;

		/// <summary>Two results of one opportunity: an emitted order stays emitted; otherwise the later one (a null later result keeps the earlier).</summary>
		public static string Merge(string previous, string next)
		{
			if (previous == Emitted)
				return Emitted;

			return next ?? previous;
		}

		/// <summary>The terminal of a refused pick, by the refusal's reason (the reasons the fill refuses a candidate for).</summary>
		public static string OfRefusal(string why) => why switch
		{
			"headroom" or "capturer" or "aircraft" => NativeLimit,
			"afford_cash" => ReserveHeld,
			_ => PolicyFiltered,
		};
	}
}
