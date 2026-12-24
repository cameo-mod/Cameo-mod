#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion


using OpenRA.Activities;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REPAIR-QUEUE-HUMAN-01: what may happen to the orders of a unit on the pad. Tested without a world.
	public static class RepairPadOrder
	{
		// The ticket holds while exactly this order runs. Stopped, replaced or finished = the ticket ends, and nothing else is touched.
		public static bool IsServing(Activity current, Activity resupply) => resupply != null && current == resupply && !resupply.IsCanceling;

		// Ends the running activity and puts the wait and a new repair between it and the orders the player queued behind it.
		// Those have not begun, so they move over as they are and run once.
		public static void Repeat(Actor unit, Activity resupply, Activity wait, Activity repair)
		{
			var later = resupply.NextActivity;
			resupply.Cancel(unit);
			resupply.Queue(wait);
			resupply.Queue(repair);
			if (later != null)
				resupply.Queue(later);
		}
	}

	// P2: a repair depot as the rally point of a factory.
	public static class RepairRallyRule
	{
		public const string OrderName = "SetRepairRally";

		// A new unit looks for its cell from ring 6 on, so the rings next to the depot stay free for units that wait for the pad.
		public const int FirstSpot = 2 * ((RepairRallyRing - 1) * (RepairRallyRing - 1) - 1);
		const int RepairRallyRing = 6;

		// After this many cells that were taken by others the unit gives up, without service, and goes on with its next order.
		public const int MaxTries = 8;

		public static bool MayTry(int tries) => tries < MaxTries;

		// Orders to the factory that end the depot rally: a plain rally point and Stop, which also clears the path.
		public static bool Clears(string order) => order is "SetRallyPoint" or "Stop";
	}

	// A waiting unit answers an attacker when it stands still, has nothing to shoot at yet, and an idle unit would do the same.
	// Above ReturnFire a unit that scans for targets has the scan for this.
	public static class RepairReturnFire
	{
		public static bool Answers(UnitStance stance, bool scans, bool standing, bool busy) =>
			standing && !busy && (stance == UnitStance.ReturnFire || (stance > UnitStance.ReturnFire && !scans));
	}
}
