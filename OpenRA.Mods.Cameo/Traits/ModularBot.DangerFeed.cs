#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// BOT-WORLD-MODEL-01 step 6 (M3-b) S2: the danger feed writer. One record per delivered attack notice, written by the victim owner's
	// ModularBot. Board state is bot state, not game state: it is never hashed. The record holds the raw facts at delivery (K4); each reader
	// applies its own fog rule and filters its own victims (K2). Writes happen inside DeliverAttack's unsynced block, before the module loop (K1).
	public sealed partial class ModularBot
	{
		DangerFeedBoard dangerBoard;

		// Called from Activate, before any hit or read: the team's board is resolved once and this owner is armed on it when DangerFeed01 is on.
		void ArmDangerFeed(OpenRA.Player p)
		{
			if (!info.DangerFeed01)
				return;

			dangerBoard = TeamBrain.For(p.World, TeamBrain.TeamKey(p.World, p)).Board<DangerFeedBoard>();
			dangerBoard.Arm(p);
		}

		// K1: the first statement of DeliverAttack's unsynced block. O(1), no allocation: one struct into the ring.
		void RecordDangerEvent(Actor self, AttackInfo e)
		{
			if (dangerBoard == null || !dangerBoard.ArmedFor(self.Owner))
				return;

			var attacker = e.Attacker;
			var attackerAlive = attacker != null && !attacker.Disposed;
			var attackerInWorld = attackerAlive && attacker.IsInWorld;
			var attackerHasPosition = attackerAlive && attacker.OccupiesSpace != null;
			var victimHasPosition = self.IsInWorld && self.OccupiesSpace != null;

			dangerBoard.Record(new BotDangerEvent(
				world.WorldTick,
				self.ActorID, self.Owner, self.Info, self.IsInWorld, self.IsDead, victimHasPosition, victimHasPosition ? self.Location : CPos.Zero,
				attacker != null ? attacker.ActorID : 0u, attackerAlive ? attacker.Owner : null, attackerAlive ? attacker.Info : null,
				attackerAlive, attacker != null && attacker.IsDead, attackerInWorld, attackerHasPosition,
				attackerHasPosition ? attacker.Location : CPos.Zero,
				attackerInWorld && attackerHasPosition ? world.Map.CellContaining(attacker.CenterPosition) : CPos.Zero,
				attackerInWorld && attacker.CanBeViewedByPlayer(self.Owner),
				e.Damage != null ? e.Damage.Value : 0));
		}
	}
}
