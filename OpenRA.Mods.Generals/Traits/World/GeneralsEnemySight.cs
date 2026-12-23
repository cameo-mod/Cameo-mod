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

// The method of GeneralsSpyVisionPower (CIA Intelligence) as a class of its own.
using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>Zero Hour's spied vision: mirrors what each wanted enemy actor sees into the shroud of the spying player and their allies. Nothing cloaked is shown.</summary>
	public sealed class GeneralsEnemySight
	{
		sealed class Seen
		{
			public CPos Cell;
			public int Range;
			public Player[] Players;
		}

		readonly Dictionary<Actor, Seen> seen = new();

		/// <summary>How many enemy actors are being looked through.</summary>
		public int Count => seen.Count;

		/// <summary>Brings the mirrored sight up to date. Call it every few ticks while the vision is on.</summary>
		public void Refresh(World world, Player spy, Func<Actor, bool> wanted)
		{
			var watchers = world.Players.Where(p => spy.RelationshipWith(p) == PlayerRelationship.Ally).ToArray();
			var gone = new HashSet<Actor>(seen.Keys);

			foreach (var a in world.ActorsHavingTrait<RevealsShroud>())
			{
				if (!a.IsInWorld || a.IsDead || spy.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || (wanted != null && !wanted(a)))
					continue;

				var range = 1024;
				foreach (var r in a.TraitsImplementing<RevealsShroud>())
					if (!r.IsTraitDisabled && r.Range.Length > range)
						range = r.Range.Length;

				gone.Remove(a);
				var cell = a.Location;
				if (seen.TryGetValue(a, out var was))
				{
					if (was.Cell == cell && was.Range == range)
						continue;

					Remove(was);
				}

				var cells = Shroud.ProjectedCellsInRange(world.Map, a.CenterPosition, WDist.Zero, new WDist(range)).ToArray();
				var now = new Seen { Cell = cell, Range = range, Players = watchers };
				foreach (var p in watchers)
					p.Shroud.AddSource(now, Shroud.SourceType.Visibility, cells);

				seen[a] = now;
			}

			foreach (var a in gone)
			{
				Remove(seen[a]);
				seen.Remove(a);
			}
		}

		/// <summary>Takes the mirrored sight away.</summary>
		public void Clear()
		{
			foreach (var s in seen.Values)
				Remove(s);

			seen.Clear();
		}

		static void Remove(Seen s)
		{
			foreach (var p in s.Players)
				p.Shroud.RemoveSource(s);
		}
	}
}
