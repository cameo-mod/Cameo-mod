#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 6 (M3-b): one recorded hit on a bot-owned actor, the raw facts at delivery time. The writer is
	/// <c>ModularBot.DeliverAttack</c>; every reader applies its own fog rule to these facts. Fields are value types or immutable
	/// references only (no list, no string, no allocation per hit). A reader that needs a fact the record lacks does not guess it.
	/// </summary>
	public readonly record struct BotDangerEvent(
		int Tick,
		uint VictimId, Player VictimOwner, ActorInfo VictimInfo, bool VictimInWorld, bool VictimDead, bool VictimHasPosition, CPos VictimCell,
		uint AttackerId, Player AttackerOwner, ActorInfo AttackerInfo, bool AttackerAlive, bool AttackerDead, bool AttackerInWorld, bool AttackerHasPosition,
		CPos AttackerLocation, CPos AttackerCenterCell, bool AttackerVisibleToVictimOwner, int Damage);

	/// <summary>
	/// The reader's view of the danger feed of one team. Events are appended in delivery order; a reader keeps its own cursor and
	/// drains everything after it before it reads or changes its danger state (drain-before-read, uncapped).
	/// </summary>
	public interface IBotDangerFeed
	{
		/// <summary>True while the owner's writer records into this feed (the owner's DangerFeed01 switch is on).</summary>
		bool ArmedFor(Player owner);

		/// <summary>Grows by one per recorded event. A reader starts with cursor 0 and keeps the value <see cref="ReadSince"/> returns.</summary>
		int Sequence { get; }

		/// <summary>
		/// Appends the events after <paramref name="cursor"/> to <paramref name="into"/>, oldest first, and returns the new cursor.
		/// Events the ring no longer holds are not returned; their count is set in <paramref name="dropped"/> (a parity failure in DEV).
		/// </summary>
		int ReadSince(int cursor, List<BotDangerEvent> into, out int dropped);
	}
}
