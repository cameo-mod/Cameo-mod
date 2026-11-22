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
using System.Collections.Generic;

namespace OpenRA.Mods.CA
{
	/// <summary>
	/// A set of named cooldowns stored as ABSOLUTE due ticks (RR-DROP-FIX-01 Fix A). A cooldown measured in world ticks must not be
	/// decremented once per module call: a round-robin gated bot calls its module once per visit, which stretches the interval N-fold.
	/// While the module is ticked every tick this blocks exactly the ticks [t, t + ticks) the old per-call countdown did.
	/// Integer arithmetic only; no per-tick upkeep.
	/// </summary>
	public sealed class IntervalGate
	{
		readonly Dictionary<string, int> due = new();

		/// <summary>Block <paramref name="name"/> from tick <paramref name="now"/> for <paramref name="ticks"/> ticks (at least this tick).</summary>
		public void Set(string name, int now, int ticks) => due[name] = now + Math.Max(1, ticks);

		public bool Blocks(string name, int now) => due.TryGetValue(name, out var d) && now < d;

		public void Clear() => due.Clear();
	}
}
