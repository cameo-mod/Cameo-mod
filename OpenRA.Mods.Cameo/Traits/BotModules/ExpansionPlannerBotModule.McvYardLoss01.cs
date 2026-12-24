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
using System.Collections.Immutable;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule : IBotMcvYardLossProvider
	{
		const int YardLossCellsPerProbe = 32;
		AblationLatch ablateMcvYardLoss;

		bool IBotMcvYardLossProvider.YardLossRecoveryEnabled => YardBindingOn && Info.McvDeployOnYardLoss01
			&& !ablateMcvYardLoss.Off(player, AblationIds.McvDeployOnYardLoss01);

		bool IBotMcvYardLossProvider.TakeYardLossMcv(Actor mcv) =>
			mcv.Owner == player && RoleOf(mcv.Info) == McvRole.Expansion && mcv.Info.HasTraitInfo<MobileInfo>() && EnsureMcvLease(mcv);

		bool IBotMcvYardLossProvider.YardLossCellSafe(Actor mcv, CPos cell) =>
			DeployProfile(mcv) is { } profile && CanDeployYardHere(mcv, cell, profile, McvLadderZones(world.WorldTick), world.WorldTick);

		bool IBotMcvYardLossProvider.YardLossDestinationSafe(CPos cell) =>
			!McvSafePolicyCA.InZone(cell, McvLadderZones(world.WorldTick), world.WorldTick)
			&& !YardEnemySide(cell, world.WorldTick) && !ExpansionClaims.ClaimedByAlly(player, cell) && YardCover(cell).Seen == 0;

		bool IBotMcvYardLossProvider.YardLossPathSafe(Actor mcv, CPos cell, IReadOnlyList<CPos> reversePath)
		{
			var now = world.WorldTick;
			var zones = McvLadderZones(now);
			var safe = McvSafeBegin();
			if (safe == null || !((IBotMcvYardLossProvider)this).YardLossDestinationSafe(cell))
				return false;

			var radius = safe.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvAbortThreatCells));
			var threats = McvVisibleThreats(now);
			var radiusSquared = (long)radius * radius;
			return McvYardLossCA.SafeEscape(mcv.Location, reversePath,
				c => McvSafePolicyCA.InZone(c, zones, now) || threats.Any(t => (t - c).LengthSquared <= radiusSquared),
				requireClearEnd: reversePath.Count > 0 && reversePath[0] == cell);
		}

		McvYardLossSite IBotMcvYardLossProvider.FindYardLossSite(Actor mcv, CPos origin, bool ownCellLast, ref int cursor,
			out CPos cell, out ImmutableArray<CPos> via, out int steps)
		{
#if CAMEO_DEV_LOGGING
			using var timing = new SafeRouteCA.Observation(player, "mcv_yard_loss");
#endif
			cell = mcv.Location;
			steps = 0;
			via = ImmutableArray<CPos>.Empty;
			if (mcv.TraitOrDefault<Mobile>() is not { PathFinder: PathFinder finder } mobile || DeployProfile(mcv) is not { } profile)
				return McvYardLossSite.None;

			var from = mobile.ToCell;
			var now = world.WorldTick;
			var zones = McvLadderZones(now);
			var cells = world.Map.FindTilesInAnnulus(origin, 1, 12).OrderBy(c => (c - origin).LengthSquared)
				.ThenBy(c => c.X).ThenBy(c => c.Y).Skip(cursor).Take(YardLossCellsPerProbe).ToArray();
			var complete = cells.Length == 0;
			if (McvYardLossCA.OwnCellAllowed(ownCellLast, complete) && CanDeployYardHere(mcv, from, profile, zones, now))
			{
				cell = from;
				return McvYardLossSite.Found;
			}

			if (complete || McvSafeBegin() is not { } safe)
				return McvYardLossSite.None;

			var targets = cells.Where(c => c != from && CanDeployYardHere(mcv, c, profile, zones, now)).ToArray();
			if (targets.Length == 0)
			{
				cursor += cells.Length;
				return McvYardLossSite.Searching;
			}

			var threatCost = safe.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvPathCostPerCell));
			var route = SafeRouteCA.For(player).Find(new SafeRouteCA.Request(now, "mcv_yard_loss_route", 0, 1, YardRouteCells,
				c => McvSafePolicyCA.PathCost(c, zones, now, threatCost),
				cost => finder.FindPathToTargetCells(mcv, from, targets, BlockedByActor.Immovable, cost, laneBias: false),
				NormalizeFrom: from));
			if (route.Status == SafeRouteCA.Status.Deferred)
				return McvYardLossSite.Searching;

			cursor += cells.Length;
			if (route.Status != SafeRouteCA.Status.Found || route.Path.Count < 2)
				return McvYardLossSite.Searching;

			var site = route.Path[^1];
			if (!targets.Contains(site)
				|| !((IBotMcvYardLossProvider)this).YardLossPathSafe(mcv, site, route.Path.Reverse().ToArray())
				|| !McvPlanVia(safe, mcv, site, route.Path.ToList(), out via, allowEscape: true))
				return McvYardLossSite.Searching;

			cell = site;
			steps = route.Path.Count - 1;
			return McvYardLossSite.Found;
		}
	}
}
