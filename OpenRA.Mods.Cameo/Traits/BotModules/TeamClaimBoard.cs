#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 7 (row bwm_team_claims, neutral): the keyed claim board of one team, a <see cref="TeamBrain"/> board
	/// (<c>TeamBrain.For(world, player).Board&lt;TeamClaimBoard&gt;()</c>). It is bot state, not game state: never hashed, written only by bot modules inside their own ticks. A member
	/// that has not been armed through <see cref="Arm"/> (its switch is off) gets <see cref="ClaimOutcome.NotArmed"/> and never reads a holder, so the row off keeps today's behaviour.
	/// The table is bounded (see <see cref="ClaimTable{TOwner}"/>); the armed list is bounded by the players of the world.
	/// </summary>
	public sealed class TeamClaimBoard
	{
		readonly ClaimTable<OpenRA.Player> table = new();
		readonly List<OpenRA.Player> armed = new();

		/// <summary>Called once per member when the switch is on (the planner arms at its first use of the board), before any claim or read.</summary>
		public void Arm(OpenRA.Player owner)
		{
			if (owner != null && !armed.Contains(owner))
				armed.Add(owner);
		}

		public bool ArmedFor(OpenRA.Player owner) => armed.Contains(owner);

		public ClaimOutcome TryClaim(OpenRA.Player owner, string key, int now, int untilTick) =>
			ArmedFor(owner) ? table.TryClaim(key, owner, now, untilTick) : ClaimOutcome.NotArmed;

		public bool Release(OpenRA.Player owner, string key) => ArmedFor(owner) && table.Release(key, owner);

		static readonly System.Predicate<OpenRA.Player> Defeated = p => p.WinState != WinState.Undefined;

		/// <summary>D7 (review N1 of slice 7): a claim a defeated member left behind is removed at once, so it does not keep the key until its expiry. True = removed.</summary>
		public bool ReleaseDefeatedHolder(OpenRA.Player reader, string key) => ArmedFor(reader) && table.ReleaseWhere(key, reader, Defeated);

		/// <summary>The holder of a live claim on the key, for an armed reader; null for a free key or an unarmed reader.</summary>
		public OpenRA.Player Holder(OpenRA.Player reader, string key, int now) => ArmedFor(reader) ? table.Holder(key, now) : null;

		public int LiveCount(int now) => table.LiveCount(now);
	}
}
