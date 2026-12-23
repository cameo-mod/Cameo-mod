#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion


using OpenRA.Mods.CA.Activities;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Units of this player that wait for a repair pad shoot back at an attacker in range, as idle units do.")]
	public class RepairPadReturnFireInfo : TraitInfo<RepairPadReturnFire> { }

	// REPAIR-QUEUE-HUMAN-01 (C2). AutoTarget answers a hit only for idle units, and a waiter is not idle. The engine tells the player
	// actor about every hit on one of its units, on every client, so the waiting unit is asked from here. The rules are
	// AutoTarget's for an idle unit that may not move. Nobody looks for a target: only the attacker itself is answered.
	public class RepairPadReturnFire : INotifyDamage
	{
		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (self.IsDead || self.CurrentActivity is not WaitForRepairPad waiting)
				return;

			var attacker = e.Attacker;
			if (e.Damage.Value < 0 || attacker == null || attacker.Disposed)
				return;

			// An attacker inside a transport: the transport is the target.
			if (!attacker.IsInWorld && attacker.TraitOrDefault<Passenger>()?.Transport is { } transport)
				attacker = transport;

			if (attacker.IsInWorld && attacker.CanBeViewedByPlayer(self.Owner) && !attacker.AppearsFriendlyTo(self))
				waiting.ReturnFire(self, attacker);
		}
	}
}
