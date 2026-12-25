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

// A Generals player starts with the 1 promotion point the original gives at rank 1
// (Zero Hour Rank.ini: Rank Private, SkillPointsNeeded 0, SciencePurchasePointsGranted 1).
// The shared lobby option "default" gives 0 at rank 1 (rules/promotions.yaml PointsPerRank default: 0, 1, 1, ...).
// This trait leaves that option and the shared PlayerPromotions trait alone: for the listed factions it adds the
// missing point on the first tick and grants the haspoints condition with its own token, which it takes back
// once the points are spent. Only the lobby options listed in Options are topped up.

using System.Collections.Generic;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Gives Generals factions the original's one promotion point at rank 1 without changing the shared lobby option.")]
	public class GeneralsRankOnePointInfo : TraitInfo, Requires<PlayerPromotionsInfo>
	{
		[Desc("Factions that get the point.")]
		public readonly HashSet<string> Factions = new();

		[Desc("Lobby values of the promotions option that are topped up.")]
		public readonly HashSet<string> Options = new() { "default" };

		[Desc("Points a rank-1 player should have at the start.")]
		public readonly int RankOnePoints = 1;

		[GrantedConditionReference]
		[Desc("Condition granted while the top-up points are unspent. Use the HasPointsCondition of PlayerPromotions.")]
		public readonly string Condition = "haspoints";

		public override object Create(ActorInitializer init) { return new GeneralsRankOnePoint(this); }
	}

	public class GeneralsRankOnePoint : INotifyCreated, ITick
	{
		readonly GeneralsRankOnePointInfo info;
		PlayerPromotions promotions;
		int added;
		bool done;
		int token = Actor.InvalidConditionToken;

		public GeneralsRankOnePoint(GeneralsRankOnePointInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			promotions = self.Trait<PlayerPromotions>();
		}

		void ITick.Tick(Actor self)
		{
			if (!done)
			{
				done = true;
				if (info.Factions.Count > 0 && !info.Factions.Contains(self.Owner.Faction.InternalName))
					return;

				var ppi = self.Info.TraitInfo<PlayerPromotionsInfo>();
				var option = self.World.LobbyInfo.GlobalSettings.OptionOrDefault(ppi.ID, ppi.PointsPerRankDefault);
				if (!info.Options.Contains(option) || !ppi.PointsPerRank.TryGetValue(option, out var perRank) || perRank.Count == 0)
					return;

				added = info.RankOnePoints - perRank[0];
				if (added <= 0)
					return;

				promotions.Points += added;
				token = self.GrantCondition(info.Condition);
				return;
			}

			if (token != Actor.InvalidConditionToken && promotions.Points <= 0)
				token = self.RevokeCondition(token);
		}
	}
}
