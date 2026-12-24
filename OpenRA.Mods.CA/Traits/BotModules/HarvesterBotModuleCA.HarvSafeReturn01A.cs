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

using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string HarvSafeReturn01A = "harv_safe_return_01a";
	}

	public partial class HarvesterBotModuleCA
	{
		AblationLatch ablateHarvSafeReturnA;

		bool HarvSafeReturnAOn => Info.HarvSafeReturnA && HarvDockQueueRowOn
			&& !ablateHarvSafeReturnA.Off(player, AblationIds.HarvSafeReturn01A);

		public static bool HarvSameDangerEpisode(int escapedSince, int currentSince, int currentUntil, int now) =>
			escapedSince == currentSince && now < currentUntil;

		bool HarvEarlyEscapeActive((int2 Region, int Since)? escaped, int now) =>
			escaped is { } mark && harvDangerUntil.TryGetValue(mark.Region, out var danger)
				&& HarvSameDangerEpisode(mark.Since, danger.Since, danger.Until, now);

		(int2 Region, int Since)? HarvDockDanger(IDockHost host, int now)
		{
			var indice = resourceMapModule?.FindClosestIndiceFromCPos(world.Map.CellContaining(host.DockPosition));
			if (indice == null || !harvDangerUntil.TryGetValue(indice.IndiceIndex, out var danger) || now >= danger.Until)
				return null;

			return (indice.IndiceIndex, danger.Since);
		}

		bool HarvReturnCellSafe(CPos cell)
		{
			if (!world.Map.Contains(cell))
				return false;

			var indice = resourceMapModule?.FindClosestIndiceFromCPos(cell);
			return indice != null && !IndiceUnsafe(indice);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvReturnDestination(Actor self, Target target, string source) =>
			HarvReturnDestination(self, world.Map.CellContaining(target.CenterPosition), source);

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvReturnDestination(Actor self, WPos position, string source) =>
			HarvReturnDestination(self, world.Map.CellContaining(position), source);

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void HarvReturnDestination(Actor self, CPos cell, string source)
		{
#if CAMEO_DEV_LOGGING
			NoteDeliveryReroute(self);
			if (decisionHub?.Decisions.Enabled != true || !HarvSafeReturnAOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat).Str("decision", "harv_destination").Long("actor_id", self.ActorID)
				.Int("x", cell.X).Int("y", cell.Y).Str("source", source));
#endif
		}
	}
}
