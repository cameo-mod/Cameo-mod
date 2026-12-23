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

// Retail SabotageInternetCenterCrateCollide.cpp: besides disabling the building that was entered,
// other->getControllingPlayer()->iterateObjects(disableInternetCenterSpyVision, frame)
// so every KINDOF_FS_INTERNET_CENTER of that player has its SpyVisionUpdate disabled until the same frame.
// This trait, on each Internet Center, grants a condition to all of its owner's Internet Centers when one of them is sabotaged.

using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Sabotaging one of the owner's Internet Centers takes spy vision away from all of them for a while.")]
	public class GeneralsInternetCenterSabotageInfo : TraitInfo
	{
		[Desc("Infiltration types that count.")]
		public readonly BitSet<TargetableType> Types;

		[GrantedConditionReference]
		[Desc("Granted to every Internet Center of the owner while spy vision is off.")]
		public readonly string Condition = "spyjammed";

		[Desc("Ticks (retail SabotageDuration 15000 ms).")]
		public readonly int Duration = 375;

		public override object Create(ActorInitializer init) { return new GeneralsInternetCenterSabotage(this); }
	}

	public class GeneralsInternetCenterSabotage : INotifyInfiltrated, ITick
	{
		readonly GeneralsInternetCenterSabotageInfo info;
		int token = Actor.InvalidConditionToken;
		int remaining;

		public GeneralsInternetCenterSabotage(GeneralsInternetCenterSabotageInfo info)
		{
			this.info = info;
		}

		void INotifyInfiltrated.Infiltrated(Actor self, Actor infiltrator, BitSet<TargetableType> types)
		{
			if (!info.Types.Overlaps(types))
				return;

			foreach (var c in self.World.ActorsWithTrait<GeneralsInternetCenterSabotage>().Where(c => c.Actor.Owner == self.Owner && !c.Actor.IsDead).ToArray())
				c.Trait.Jam(c.Actor);
		}

		void Jam(Actor self)
		{
			remaining = info.Duration;
			if (token == Actor.InvalidConditionToken)
			{
				token = self.GrantCondition(info.Condition);
				Log.Write("debug", "GeneralsInternetCenterSabotage: " + self.Info.Name + " " + self.ActorID + " spy vision off tick " + self.World.WorldTick);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (token == Actor.InvalidConditionToken || --remaining > 0)
				return;

			token = self.RevokeCondition(token);
			Log.Write("debug", "GeneralsInternetCenterSabotage: " + self.Info.Name + " " + self.ActorID + " spy vision back tick " + self.World.WorldTick);
		}
	}
}
