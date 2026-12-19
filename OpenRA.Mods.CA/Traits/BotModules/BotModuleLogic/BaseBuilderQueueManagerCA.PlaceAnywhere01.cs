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
using OpenRA.Traits;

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

		// PLACE-ANYWHERE-02 (ChatGPT S10 review R_CHATGPT_S10_FABLE_01 A1, A2 and triage row 3; row place_anywhere_02): the search domain is the engine's own domain.
		// Row off = PLACE-ANYWHERE-01 as it was (own providers only, no map rectangle, a finished pass is final).
		// Not in scope: a plug and a deferring law refinery are not searched (their own paths and protection rules stand).
		AblationLatch ablatePlaceAnywhere02;
		bool PlaceAnywhere02On => PlaceAnywhereOn && baseBuilder.PlaceAnywhereFullDomainArmed && !ablatePlaceAnywhere02.Off(player, AblationIds.PlaceAnywhere02);
		long placeAnywhereSignature;
		int placeAnywhereRestarts;

		// The buildings whose surroundings the pass scans: our own buildable-area buildings, and with the row on and the lobby's ally build option also the allied ones this
		// player can see (the fog rule: an allied building out of view is not read; the engine's test still decides every cell).
		List<Actor> PlaceAnywhereProviders()
		{
			var list = playerBuildings.Where(b => !b.IsDead && b.IsInWorld && b.Info.HasTraitInfo<GivesBuildableAreaInfo>()).ToList();
			if (!PlaceAnywhere02On || !(world.WorldActor.TraitOrDefault<MapBuildRadius>()?.AllyBuildRadiusEnabled ?? false))
				return list;

			foreach (var a in world.ActorsHavingTrait<GivesBuildableArea>())
				if (!a.IsDead && a.IsInWorld && (ClearPlanOn ? PlanCellOccupant.Of(player, a) == PlanCellOccupant.Relation.Ally : (a.Owner != player && a.Owner.RelationshipWith(player) == PlayerRelationship.Ally))
					&& a.Info.HasTraitInfo<BuildingInfo>() && a.CanBeViewedByPlayer(player))
					list.Add(a);

			return list;
		}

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
			NotePlaceAnywhereStep();
			var bi = actorInfo.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null)
			{
				placeAnywhereComplete = true;
				return (null, true);
			}

			// A pass not visited for 600 ticks is stale (the item left and came back): it restarts.
			if (placeAnywhereItem != item || placeAnywhereRects == null || world.WorldTick - placeAnywhereLastTick > 600)
			{
				// PLACE-ANYWHERE-02: the restart count belongs to one item's run of visits; another item, or the same one after a long gap, starts at 0.
				if (placeAnywhereItem != item || world.WorldTick - placeAnywhereLastTick > 600)
					placeAnywhereRestarts = 0;
				if (placeAnywhereItem != item || world.WorldTick - placeAnywhereLastTick > 600)
					placeGapPhase = 0;

				placeAnywhereItem = item;
				placeAnywhereCursor = default;
				placeAnywhereSeen = new HashSet<CPos>();
				placeAnywhereTested = 0;
				var rba = actorInfo.TraitInfoOrDefault<RequiresBuildableAreaInfo>();
				var adjacent = rba?.Adjacent ?? 2;
				var baseCenter = baseBuilder.GetBaseCenterForActor(actorInfo);

				// PLACE-ANYWHERE-GAP-01: the pass's fragile class, base centre and enemy anchor (the rear is read from them). The phase is the pass's, not the restart's.
				placeGapFragile = PlaceGapOn && baseBuilder.IsFragileType(item);
				placeGapBase = baseCenter;
				placeGapAnchor = PlaceGapOn ? ClosestEnemyBuildingCell(baseCenter) : null;

				// Providers nearest the base centre first, ActorID breaking ties: the cells next to the base are tried before the outposts.
				var providers = PlaceAnywhereProviders();
				placeAnywhereSignature = PlaceAnywhereCA.ProviderSignature(providers.Select(b => b.ActorID).ToArray());
				var rects = providers
					.OrderBy(b => (b.Location - baseCenter).LengthSquared).ThenBy(b => b.ActorID)
					.Select(b =>
					{
						var pd = b.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
						return PlaceAnywhereCA.CandidateRect(b.Location.X, b.Location.Y, pd.X, pd.Y, bi.Dimensions.X, bi.Dimensions.Y, adjacent);
					})
					.ToList();

				// PLACE-ANYWHERE-02 (A1): an item with no RequiresBuildableArea is legal on any map cell for the engine, so its pass ends with the whole map (the legality test below still decides every cell).
				if (PlaceAnywhereCA.NeedsMapRect(PlaceAnywhere02On, rba != null))
				{
					var bounds = world.Map.Bounds;
					rects.Add(new PlaceAnywhereCA.Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
				}

				placeAnywhereRects = rects.ToArray();
			}

			placeAnywhereLastTick = world.WorldTick;
			var step = PlaceAnywhereCA.Scan(placeAnywhereRects, placeAnywhereCursor, PlaceAnywhereCA.CellBudget, placeAnywhereSeen,
				cell => world.Map.Contains(cell)
					&& world.CanPlaceBuilding(cell, actorInfo, bi, null)
					&& bi.IsCloseEnoughToBase(world, player, actorInfo, producer, cell)
					&& !baseBuilder.PlacementMasked(item, cell)
					&& PlaceAnywhereGapOk(actorInfo, bi, cell));

			placeAnywhereCursor = step.Next;
			placeAnywhereTested += step.Tested;
			placeAnywhereTestedTotal = placeAnywhereTested;

			// PLACE-ANYWHERE-02 (A2): a pass that ended with no cell proves nothing when a provider appeared or left while it ran; it runs again from the current set (bounded).
			if (step.Complete && step.Found == null && PlaceAnywhereCA.PassMustRestart(PlaceAnywhere02On, placeAnywhereSignature,
				PlaceAnywhereCA.ProviderSignature(PlaceAnywhereProviders().Select(b => b.ActorID).ToArray()), placeAnywhereRestarts))
			{
				placeAnywhereRestarts++;
				placeAnywhereRects = null;
				placeAnywhereFound = false;
				placeAnywhereComplete = false;
				placeGapPhase = 0; // PLACE-ANYWHERE-GAP-01: the rerun over the new providers starts with the gap again
				return (null, false);
			}

			// PLACE-ANYWHERE-GAP-01 (USER 12-14): a fragile item whose gap-legal rear pass found nothing runs once more in the rear without the gap. Never forward.
			if (step.Complete && step.Found == null && placeGapFragile && placeGapPhase == 0)
			{
				placeGapPhase = 1;
				placeAnywhereRects = null;
				placeAnywhereFound = false;
				placeAnywhereComplete = false;
				return (null, false);
			}

			placeAnywhereFound = step.Found != null;
			placeAnywhereComplete = step.Complete || step.Found != null;
			placeGapReason = PlaceGapOn && step.Found != null ? PlaceGapReasonFor(step.Found.Value, placeGapFragile && placeGapPhase == 1) : null;

			// A found cell or a finished pass ends the pass; the next READY item starts a fresh one.
			if (step.Found != null || step.Complete)
			{
				placeAnywhereRects = null;
				placeGapPhase = 0;
			}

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
