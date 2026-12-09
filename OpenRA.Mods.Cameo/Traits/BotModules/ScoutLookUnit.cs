#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// OBSERVATION-GAP P0 D2(e) look-unit (ablation row scout_look_unit; DELTA_01 C3, DELTA_02 K2, DELTA_03 0cb456df N1 option (b)). While a scout-interest provider
	/// publishes a cell the bot does not see and the scout module holds no scout, the module borrows ONE cheap idle combat unit from the squad manager's idle pool for a
	/// single look, under a Scout lease (TryClaim with token, ScoutLeaseTicks, its own heartbeat). The claim takes only the lease: the unit stays in the pool list, the
	/// squad manager's pool sweep drops it (pool and activeUnits) and FindNewUnits re-adopts it after the lease ends. Every release is BotMissionLease.EndHeld; nothing is
	/// ever added back to the pool here. World-free rules, for the tests.
	/// </summary>
	public static class ScoutLookUnit
	{
		/// <summary>Start a look: the row is on, a lease service exists (option (b) needs the pool sweep, which needs leases; none = fail closed), no scout is held, no
		/// look-unit is held, and an interest cell is published that the bot does not see.</summary>
		public static bool ShouldStart(bool rowOn, bool leasesPresent, int scouts, bool lookHeld, bool interestCell) =>
			rowOn && leasesPresent && scouts == 0 && !lookHeld && interestCell;

		/// <summary>K2 / C3 candidate: an own, orderable, armed ground unit from the idle pool that no squad holds, no other module leases, and that is no scout type
		/// (those are the scout path's), no building, harvester, aircraft or naval unit, and not excluded from squads.</summary>
		public static bool Eligible(bool cannotBeOrdered, bool squadOwned, bool claimedByOther, bool scoutType, bool armed, bool mobile,
			bool building, bool harvester, bool aircraft, bool naval, bool excludedFromSquads) =>
			!cannotBeOrdered && !squadOwned && !claimedByOther && !scoutType && armed && mobile
			&& !building && !harvester && !aircraft && !naval && !excludedFromSquads;

		/// <summary>The cheapest candidate wins; ties go to the lower actor id (deterministic).</summary>
		public static bool Cheaper(int cost, uint id, int bestCost, uint bestId) =>
			cost < bestCost || (cost == bestCost && id < bestId);

		/// <summary>The renewal kept the lease, but it is not the lease the look was claimed under (it expired and was taken afresh): the look is over.</summary>
		public static bool TokenMoved(long claimedToken, long currentToken) => claimedToken != 0 && currentToken != claimedToken;

		/// <summary>
		/// Why the look ends this scan, or null to keep it. Order: gone (dead, out of the world, not ours), row_off (row or lease service off), lease_lost (renewal refused,
		/// or the token moved), scout_appeared (a real scout is held), done (the look cell is in view), served (no provider publishes the cell any more), aborted (the unit
		/// stopped after the order latency without seeing the cell).
		/// </summary>
		public static string EndReason(bool gone, bool rowOn, bool renewed, bool tokenMoved, bool scoutHeld, bool cellVisible, bool interestPublished, bool idleAfterLatency)
		{
			if (gone)
				return "gone";

			if (!rowOn)
				return "row_off";

			if (!renewed || tokenMoved)
				return "lease_lost";

			if (scoutHeld)
				return "scout_appeared";

			if (cellVisible)
				return "done";

			if (!interestPublished)
				return "served";

			if (idleAfterLatency)
				return "aborted";

			return null;
		}
	}
}
