#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion


using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class DefenseCoveragePlanner : IBotFrontDefenseObjectiveAdvisor
	{
		const int ObjectivePlacementBudget = 32;

		internal bool HasObjectiveCoverage(CPos anchor)
		{
			foreach (var turret in CoverTurrets.Values)
				if (turret.Actor.Owner == player && turret.Actor.IsInWorld && !turret.Actor.IsDead
					&& CoversCell(turret.Cell, turret.Range, anchor) && ObjectiveDefenseActive(turret.Actor))
					return true;

			return false;
		}

		CPos? IBotFrontDefenseObjectiveAdvisor.ChooseCoveringDefense(ActorInfo defense, CPos anchor,
			Func<CPos, bool> clearsFootprint, Func<CPos, bool> canPlace)
		{
			var range = Math.Min(MaxRangeCells(defense), world.Map.Grid.MaximumTileSearchRange);
			if (range <= 0 || BaseBuilderQueueEvalCA.IsDedicatedAntiAir(defense))
				return null;

			return SelectObjectiveSite(anchor, range, Math.Max(1, Info.MaxCandidates),
				min => world.Map.FindTilesInAnnulus(anchor, min, range), clearsFootprint, canPlace);
		}

		// If a full inner square of placement origins is blocked, its inscribed
		// circle is also blocked. Stop at the first square with an opening, so
		// an asymmetric footprint cannot hide a valid closer side of the anchor.
		static int ObjectiveAnnulusStart(CPos anchor, int range, Func<CPos, bool> clearsFootprint)
		{
			if (clearsFootprint(anchor))
				return 0;

			var checks = 2 * ObjectivePlacementBudget;
			for (var ring = 1; ring <= range; ring++)
				for (var i = -ring; i < ring; i++)
				{
					checks -= 4;
					if (checks < 0 || clearsFootprint(anchor + new CVec(i, -ring))
						|| clearsFootprint(anchor + new CVec(ring, i))
						|| clearsFootprint(anchor + new CVec(-i, ring))
						|| clearsFootprint(anchor + new CVec(-ring, -i)))
						return ring;
				}

			return range + 1;
		}

		internal static CPos? SelectObjectiveSite(CPos anchor, int range, int budget,
			Func<int, IEnumerable<CPos>> annulus, Func<CPos, bool> clearsFootprint, Func<CPos, bool> canPlace)
		{
			var minimum = ObjectiveAnnulusStart(anchor, range, clearsFootprint);
			if (minimum > range)
				return null;

			var checks = Math.Min(ObjectivePlacementBudget, budget);
			var cells = 4 * ObjectivePlacementBudget;
			foreach (var cell in annulus(minimum))
			{
				if (cells-- == 0)
					break;

				if (!CoversCell(cell, range, anchor) || !clearsFootprint(cell))
					continue;

				if (checks-- == 0)
					break;

				if (canPlace(cell))
					return cell;
			}

			return null;
		}
	}
}
