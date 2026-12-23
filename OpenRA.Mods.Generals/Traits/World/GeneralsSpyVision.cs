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

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Zero Hour SpyVisionUpdate without a button (the China Internet Center's satellite hacks): while enabled, the owner and allies see what the matching enemy actors see.",
		"With an Interval it waits that long, is on for Duration, and repeats. Disabling or pausing switches it off and restarts the wait. Nothing cloaked is shown.")]
	public class GeneralsSpyVisionInfo : PausableConditionalTraitInfo
	{
		[Desc("Only look through enemy buildings that provide a base (command centers and construction yards).")]
		public readonly bool BaseProvidersOnly = false;

		[Desc("Ticks the vision lasts in each cycle. Only used with an Interval.")]
		public readonly int Duration = 0;

		[Desc("Ticks between two looks. 0 keeps the vision on for good.")]
		public readonly int Interval = 0;

		public override object Create(ActorInitializer init) { return new GeneralsSpyVision(this); }
	}

	public class GeneralsSpyVision : PausableConditionalTrait<GeneralsSpyVisionInfo>, ITick, INotifyRemovedFromWorld, INotifyOwnerChanged
	{
		// a unit moves a fraction of a cell between two refreshes
		const int RefreshTicks = 5;

		readonly GeneralsEnemySight sight = new();
		int clock;

		public GeneralsSpyVision(GeneralsSpyVisionInfo info)
			: base(info) { }

		/// <summary>Whether the vision is on this many ticks after the trait was switched on.</summary>
		public static bool IsOn(int ticks, int interval, int duration)
		{
			return interval <= 0 || ticks % (interval + duration) >= interval;
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused)
			{
				clock = 0;
				Off(self, "disabled");
				return;
			}

			if (!IsOn(clock, Info.Interval, Info.Duration))
				Off(self, "time up");
			else if (clock % RefreshTicks == 0 || sight.Count == 0)
				On(self);

			clock++;
		}

		void On(Actor self)
		{
			var started = sight.Count == 0;
			sight.Refresh(self.World, self.Owner, Info.BaseProvidersOnly ? IsBase : null);

			// one line each time the vision comes on and goes off, so a proof run shows both
			if (started && sight.Count > 0)
				Log.Write("debug", "GeneralsSpyVision: " + self.Info.Name + " sees through " + sight.Count + " enemy actors" + (Info.BaseProvidersOnly ? " (bases only)" : "") + " tick " + self.World.WorldTick);
		}

		void Off(Actor self, string why)
		{
			if (sight.Count == 0)
				return;

			sight.Clear();
			Log.Write("debug", "GeneralsSpyVision: " + self.Info.Name + " off (" + why + ")" + (Info.BaseProvidersOnly ? " (bases only)" : "") + " tick " + self.World.WorldTick);
		}

		static bool IsBase(Actor a)
		{
			return a.Info.HasTraitInfo<BaseProviderInfo>() && a.Info.HasTraitInfo<BuildingInfo>();
		}

		protected override void TraitDisabled(Actor self)
		{
			clock = 0;
			Off(self, "disabled");
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner) { Off(self, "captured"); }

		// killed and sold both take the building out of the world
		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self) { Off(self, "removed"); }
	}
}
