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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Seeds a ring of mine actors around the building and replaces them as they are ",
		"consumed. Written for the Generals content, which uses this on the Chinese command ",
		"buildings. OpenRA's Minelayer is a unit that drives out and lays mines, which is a ",
		"different thing entirely.")]
	public class LaysMinefieldInfo : ConditionalTraitInfo
	{
		[ActorReference]
		[FieldLoader.Require]
		[Desc("Mine actor to place.")]
		public readonly string Mines = null;

		[Desc("Cell offsets from the building's own location to place mines at.")]
		public readonly CVec[] Locations = [];

		[Desc("Ticks between sweeps that replace any missing mines. Zero lays the field once.")]
		public readonly int RecreationInterval = 0;

		public override object Create(ActorInitializer init) { return new LaysMinefield(this); }
	}

	public class LaysMinefield : ConditionalTrait<LaysMinefieldInfo>, ITick
	{
		readonly Dictionary<CVec, Actor> mines = [];
		int ticks;

		public LaysMinefield(LaysMinefieldInfo info)
			: base(info) { }

		protected override void TraitEnabled(Actor self)
		{
			ticks = 0;
		}

		protected override void TraitDisabled(Actor self)
		{
			RemoveAll(self);
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || Info.Locations.Length == 0 || Info.Mines == null)
				return;

			if (--ticks > 0)
				return;

			ticks = Info.RecreationInterval > 0 ? Info.RecreationInterval : int.MaxValue;
			Lay(self);
		}

		void Lay(Actor self)
		{
			foreach (var offset in Info.Locations)
			{
				if (mines.TryGetValue(offset, out var existing) && existing.IsInWorld && !existing.IsDead)
					continue;

				var cell = self.Location + offset;
				if (!self.World.Map.Contains(cell))
					continue;

				// Do not stack a mine on top of anything already sitting there.
				if (self.World.ActorMap.GetActorsAt(cell).Any())
					continue;

				self.World.AddFrameEndTask(w =>
				{
					var mine = w.CreateActor(Info.Mines,
					[
						new LocationInit(cell),
						new OwnerInit(self.Owner),
					]);

					mines[offset] = mine;
				});
			}
		}

		void RemoveAll(Actor self)
		{
			var current = mines.Values.ToArray();
			mines.Clear();
			self.World.AddFrameEndTask(w =>
			{
				foreach (var mine in current)
					if (mine.IsInWorld && !mine.IsDead)
						mine.Dispose();
			});
		}
	}
}
