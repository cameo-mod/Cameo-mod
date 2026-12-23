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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Stock Zero Hour SpyVisionSpecialPower (CIA Intelligence, AmericaStrategyCenter): for Duration ticks the owner and allies see what every enemy",
		"unit and building can see. Stock SpyVisionUpdate mirrors each enemy object's own vision to the spying player, so the reveal follows them as they",
		"move; it shows nothing cloaked. It ends early if the building is lost, and stops while the building is disabled.")]
	public class GeneralsSpyVisionPowerInfo : SupportPowerInfo
	{
		[Desc("Ticks the vision lasts (stock BaseDuration 30000 ms).")]
		public readonly int Duration = 750;

		public override object Create(ActorInitializer init) { return new GeneralsSpyVisionPower(init.Self, this); }
	}

	public class GeneralsSpyVisionPower : SupportPower, ITick, INotifyRemovedFromWorld
	{
		// Refreshing every few ticks keeps the cost down; a unit moves a fraction of a cell in between
		const int RefreshTicks = 5;

		sealed class Seen
		{
			public CPos Cell;
			public int Range;
			public Player[] Players;
		}

		readonly GeneralsSpyVisionPowerInfo info;
		readonly Dictionary<Actor, Seen> seen = new();
		Player spy;
		int remaining;

		public GeneralsSpyVisionPower(Actor self, GeneralsSpyVisionPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			// No target: stock's button fires at once
			self.World.IssueOrder(new Order(order, manager.Self, false));
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			base.Activate(self, order, manager);
			PlayLaunchSounds();
			Clear();
			spy = self.Owner;
			remaining = info.Duration;
			Refresh(self);
		}

		void ITick.Tick(Actor self)
		{
			if (remaining <= 0)
				return;

			if (--remaining == 0 || self.Owner != spy)
			{
				remaining = 0;
				Clear();
				return;
			}

			if (IsTraitDisabled || IsTraitPaused)
			{
				Clear();
				return;
			}

			if (remaining % RefreshTicks == 0)
				Refresh(self);
		}

		void Refresh(Actor self)
		{
			var world = self.World;
			var watchers = world.Players.Where(p => spy.RelationshipWith(p) == PlayerRelationship.Ally).ToArray();
			var gone = new HashSet<Actor>(seen.Keys);

			foreach (var a in world.ActorsHavingTrait<RevealsShroud>())
			{
				if (!a.IsInWorld || a.IsDead || spy.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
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

		static void Remove(Seen s)
		{
			foreach (var p in s.Players)
				p.Shroud.RemoveSource(s);
		}

		void Clear()
		{
			foreach (var s in seen.Values)
				Remove(s);

			seen.Clear();
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			remaining = 0;
			Clear();
		}
	}
}
