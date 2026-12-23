#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	// DEPOT-BEHIND-FRONT-01 (row depot_behind_front_01): the bot side of DepotSetbackCA. Only the site of the service depot changes: the crawl search
	// ranks it behind the own front defences. Nothing is started, held or cancelled here. Row off, or no front: the depot ranks as before.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateDepotBehindFront;

		bool DepotBehindFrontOn => baseBuilder.DepotBehindFrontArmed && !ablateDepotBehindFront.Off(player, AblationIds.DepotBehindFront01);

		DepotSetbackCA.Line? DepotSetbackLine(CrawlFrame frame)
		{
			if (!DepotBehindFrontOn)
				return null;

			// The planner's front-defence cell; with none, the nearest enemy building the bot has seen (the crawl lane).
			var front = baseBuilder.RefineryLawProvider()?.FrontDefenceCell ?? frame?.Lane;
			if (front == null)
				return null;

			var cells = RefineryLearn.Resolve(CrawlKnobs(), DepotSetbackCA.Knob, baseBuilder.Info.DepotSetbackCells,
				DepotSetbackCA.MinCells, DepotSetbackCA.MaxCells);
			return DepotSetbackCA.Find(baseBuilder.CrawlHome, front,
				(playerBuildings ?? []).Where(a => !a.IsDead && a.IsInWorld && IsGroundDefence(a.Info)).Select(a => a.Location), cells);
		}
	}
}
