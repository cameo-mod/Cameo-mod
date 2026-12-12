#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7, D8), log only: the row air_intel_latch. The air-intel gate (dedicated anti-air) latches open per enemy at the first remembered enemy
	/// aircraft or aircraft-producing structure; the row names what opened it. Pure line builder, no world access.
	/// </summary>
	public static class AirIntelLatchLog
	{
		public const string Module = "master_ai";
		public const string Aircraft = "aircraft";
		public const string Producer = "producer";

		/// <summary>An aircraft wins over a producer (an actor can be remembered as both only by a rules oddity).</summary>
		public static string Kind(bool aircraft) => aircraft ? Aircraft : Producer;

		public static BotDecisionLine Line(int seat, int tick, string enemy, string actorType, bool aircraft, CPos cell, int seenTick)
		{
			return BotDecisionLine.Begin("decision", tick, Module)
				.Int("seat", seat)
				.Str("decision", "air_intel_latch")
				.Str("reason", Kind(aircraft))
				.Str("enemy", enemy ?? "")
				.Str("actor", actorType ?? "")
				.Str("opened_by", Kind(aircraft))
				.Int("cx", cell.X)
				.Int("cy", cell.Y)
				.Int("seen_tick", seenTick);
		}
	}
}
