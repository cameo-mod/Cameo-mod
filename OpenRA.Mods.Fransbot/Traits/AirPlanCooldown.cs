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

using System.Collections.Generic;

namespace OpenRA.Mods.Common.Traits
{
	public sealed class AirPlanCooldownInfo : ConditionalTraitInfo
	{
		[Desc("Keep failed capture-run air plans across discarded missions for the commander's existing retry interval.")]
		public readonly bool RememberFailures = false;

		public override object Create(ActorInitializer init) => new AirPlanCooldown(this);
	}

	public sealed class AirPlanCooldown : ConditionalTrait<AirPlanCooldownInfo>
	{
		public AirPlanCooldown(AirPlanCooldownInfo info) : base(info) { }

		readonly AirPlanFailures failures = new();
		public AirPlanFailures Active => !IsTraitDisabled && Info.RememberFailures ? failures : null;

		protected override void TraitDisabled(Actor self) => failures.Clear();
	}

	// One player, no Actor references. A hit never advances the deadline.
	public sealed class AirPlanFailures
	{
		public readonly record struct Key(uint Passenger, uint Target, uint Craft);
		public readonly record struct Geometry(CPos Pickup, CPos Drop, int Terrain, int Risk);
		readonly Dictionary<Key, (Geometry Facts, long Until)> entries = new();
		readonly Queue<(Key Key, long Until)> expiry = new();

		public void Clear()
		{
			entries.Clear();
			expiry.Clear();
		}

		public bool Holds(Key key, Geometry now, int tick, int tolerance)
		{
			if (!entries.TryGetValue(key, out var failed) || tick >= failed.Until ||
				now.Terrain != failed.Facts.Terrain || now.Risk != failed.Facts.Risk)
				return false;

			// Same geometry as CachedPlanGeometryStillMatches on a negative result.
			var limit = tolerance * tolerance;
			return (now.Pickup - failed.Facts.Pickup).LengthSquared <= limit &&
				(now.Drop - failed.Facts.Drop).LengthSquared <= limit;
		}

		public void Record(Key key, Geometry facts, int tick, int cooldown, bool success)
		{
			// Fixed retry interval per commander. Never sweep the table on a busy tick.
			for (var i = 0; i < 4 && expiry.TryPeek(out var old) && old.Until <= tick; i++)
			{
				expiry.Dequeue();
				if (entries.TryGetValue(old.Key, out var current) && current.Until == old.Until)
					entries.Remove(old.Key);
			}

			if (success || cooldown <= 0)
			{
				entries.Remove(key);
				return;
			}

			var until = (long)tick + cooldown;
			entries[key] = (facts, until);
			expiry.Enqueue((key, until));
		}
	}
}
