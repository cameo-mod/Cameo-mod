#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 6 (M3-b) S2: the danger feed of one team, a <see cref="TeamBrain"/> board. It is bot state, not game state:
	/// it is never hashed, and it is written only from <c>ModularBot.DeliverAttack</c>, inside <c>Sync.RunUnsynced</c>, the same place
	/// as the modules that read it. Every member bot writes its own victims; each reader keeps only the victims it owns (K2).
	/// </summary>
	public sealed class DangerFeedBoard : IBotDangerFeed
	{
		/// <summary>Fixed perf budget: events kept per team. A reader that drains at least once per this many hits never drops one.</summary>
		public const int RingCapacity = 512;

		readonly DangerFeedCore<BotDangerEvent> core = new(RingCapacity);
		readonly List<OpenRA.Player> armed = new();

		/// <summary>Called once per owner from ModularBot.Activate when its DangerFeed01 switch is on, before any hit or read.</summary>
		public void Arm(OpenRA.Player owner)
		{
			if (!armed.Contains(owner))
				armed.Add(owner);
		}

		public bool ArmedFor(OpenRA.Player owner) => armed.Contains(owner);

		public int Sequence => core.Sequence;

		/// <summary>Records one delivered hit. The writer checks <see cref="ArmedFor"/> first; this is a plain ring append.</summary>
		public void Record(in BotDangerEvent ev) => core.Append(ev);

		public int ReadSince(int cursor, List<BotDangerEvent> into, out int dropped) => core.ReadSince(cursor, into, out dropped);
	}
}
