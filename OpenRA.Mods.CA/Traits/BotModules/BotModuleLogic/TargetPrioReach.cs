#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TARGET-PRIO TP-1 (02 F2): the squad's reach set is the union of the target types its members expose. An enemy can
	/// hit the squad when one of its armaments lists a target type of that union. Known limit, kept on purpose: a
	/// weapon's invalid target types are not applied to the union (they are per member), so the test can say "can hit"
	/// for a weapon that excludes every member; it never says "cannot hit" for one that can.
	/// </summary>
	public static class TargetPrioReach
	{
		public static BitSet<TargetableType> Union(IEnumerable<BitSet<TargetableType>> memberTargetTypes)
		{
			var reach = default(BitSet<TargetableType>);
			foreach (var types in memberTargetTypes)
				reach = reach.Union(types);

			return reach;
		}

		public static bool CanHit(IReadOnlyList<BitSet<TargetableType>> armamentValidTargets, BitSet<TargetableType> reach)
		{
			if (armamentValidTargets == null)
				return false;

			for (var i = 0; i < armamentValidTargets.Count; i++)
				if (armamentValidTargets[i].Overlaps(reach))
					return true;

			return false;
		}
	}

	/// <summary>
	/// The class per (enemy actor type, own reach set), computed once per pair. There are few reach sets (ground, air,
	/// ground plus air ...), so the table stays small. The factory is the only place that reads rules.
	/// </summary>
	public sealed class TargetPrioClassCache
	{
		readonly Dictionary<(string Type, BitSet<TargetableType> Reach), TargetClass> classes = [];
		readonly Func<string, BitSet<TargetableType>, TargetClass> classify;

		public TargetPrioClassCache(Func<string, BitSet<TargetableType>, TargetClass> classify)
		{
			this.classify = classify;
		}

		public int Count => classes.Count;

		public TargetClass Get(string actorType, BitSet<TargetableType> reach)
		{
			var key = (actorType, reach);
			if (!classes.TryGetValue(key, out var c))
				classes[key] = c = classify(actorType, reach);

			return c;
		}
	}
}
