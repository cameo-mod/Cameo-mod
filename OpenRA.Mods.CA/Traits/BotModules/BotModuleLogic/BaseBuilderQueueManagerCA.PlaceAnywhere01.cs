#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PLACE-ANYWHERE-01 (playtest 12-09, USER: "there is always a space somewhere"). The READY building the preferred zone could not place is searched
	// over every cell near our own buildable-area buildings, with the engine's own legality (CanPlaceBuilding + IsCloseEnoughToBase). Same placement
	// legality as a human; no bot-only cell. Front/back, crawl aim and base distance only RANK the cells (they come first); they never veto.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablatePlaceAnywhere;
		bool PlaceAnywhereOn => baseBuilder.PlaceAnywhereArmed && !ablatePlaceAnywhere.Off(player, AblationIds.PlaceAnywhere01);

		readonly BotDecisionReasonTracker placeAnywhereLog = new("place_anywhere");

		// The resumable pass: which item it serves, its candidate rectangles, the cursor, the cells already tested in this pass and the running total.
		string placeAnywhereItem;
		PlaceAnywhereCA.Rect[] placeAnywhereRects;
		PlaceAnywhereCA.Cursor placeAnywhereCursor;
		HashSet<CPos> placeAnywhereSeen;
		int placeAnywhereTested;
		int placeAnywhereLastTick;

		// The verdict of this visit's search, read by the saturation cancel gate (reset at the top of each placement visit).
		bool placeAnywhereRan;
		bool placeAnywhereComplete;
		bool placeAnywhereFound;
		int placeAnywhereTestedTotal;

		// Set while ChooseBuildLocation is called again after a front/back Hold: the advisor ranks, it never vetoes.
		bool bypassFrontBackHold;

		void PlaceAnywhereReset()
		{
			placeAnywhereRan = false;
			placeAnywhereComplete = false;
			placeAnywhereFound = false;
			placeAnywhereTestedTotal = 0;
		}

		// One bounded visit of the whole-area search for a READY building. Found = the cell to place at; otherwise Complete says whether the pass ran to its end
		// (no legal cell anywhere in our buildable area) or only used up this visit's budget (the building stays READY and the next visit resumes).
		(CPos? Cell, bool Complete) PlaceAnywhereSearch(string item, ActorInfo actorInfo, Actor producer)
		{
			placeAnywhereRan = true;
			var bi = actorInfo.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null)
			{
				placeAnywhereComplete = true;
				return (null, true);
			}

			// A pass not visited for 600 ticks is stale (the item left and came back): it restarts.
			if (placeAnywhereItem != item || placeAnywhereRects == null || world.WorldTick - placeAnywhereLastTick > 600)
			{
				placeAnywhereItem = item;
				placeAnywhereCursor = default;
				placeAnywhereSeen = new HashSet<CPos>();
				placeAnywhereTested = 0;
				var adjacent = actorInfo.TraitInfoOrDefault<RequiresBuildableAreaInfo>()?.Adjacent ?? 2;
				var baseCenter = baseBuilder.GetBaseCenterForActor(actorInfo);

				// Providers nearest the base centre first, ActorID breaking ties: the cells next to the base are tried before the outposts.
				placeAnywhereRects = playerBuildings
					.Where(b => !b.IsDead && b.IsInWorld && b.Info.HasTraitInfo<GivesBuildableAreaInfo>())
					.OrderBy(b => (b.Location - baseCenter).LengthSquared).ThenBy(b => b.ActorID)
					.Select(b =>
					{
						var pd = b.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
						return PlaceAnywhereCA.CandidateRect(b.Location.X, b.Location.Y, pd.X, pd.Y, bi.Dimensions.X, bi.Dimensions.Y, adjacent);
					})
					.ToArray();
			}

			placeAnywhereLastTick = world.WorldTick;
			var step = PlaceAnywhereCA.Scan(placeAnywhereRects, placeAnywhereCursor, PlaceAnywhereCA.CellBudget, placeAnywhereSeen,
				cell => world.Map.Contains(cell)
					&& world.CanPlaceBuilding(cell, actorInfo, bi, null)
					&& bi.IsCloseEnoughToBase(world, player, actorInfo, producer, cell)
					&& !baseBuilder.PlacementMasked(item, cell));

			placeAnywhereCursor = step.Next;
			placeAnywhereTested += step.Tested;
			placeAnywhereTestedTotal = placeAnywhereTested;
			placeAnywhereFound = step.Found != null;
			placeAnywhereComplete = step.Complete || step.Found != null;

			// A found cell or a finished pass ends the pass; the next READY item starts a fresh one.
			if (step.Found != null || step.Complete)
				placeAnywhereRects = null;

			return (step.Found, step.Complete);
		}

		// Decision-log line (topic place_anywhere): the reason change or 300 ticks writes one; a cancel or a placement is always written. Observation only.
		void PlaceAnywhereLog(string reason, string item, CPos? cell, bool force)
		{
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			var line = placeAnywhereLog.Note(world.WorldTick, "base_builder", Array.IndexOf(world.Players, player), reason, force);
			if (line == null)
				return;

			line.Str("item", item).Int("tested", placeAnywhereTestedTotal).Bool("complete", placeAnywhereComplete).Bool("found", placeAnywhereFound).Int("fail_count", failCount);
			if (cell != null)
				line.Int("cell_x", cell.Value.X).Int("cell_y", cell.Value.Y);

			sink.Commit(line);
		}
	}
}
