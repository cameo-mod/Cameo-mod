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
using System.Runtime.CompilerServices;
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
		ProductionItem placeAnywhereItem;
		PlaceAnywhereCA.Rect[] placeAnywhereRects;
		int placeAnywhereProviderRectCount;
		PlaceAnywhereCA.Cursor placeAnywhereCursor;
		HashSet<CPos> placeAnywhereSeen;
		int placeAnywhereTested;
		int placeAnywhereLastTick;

		// The verdict of this visit's search, read by the saturation cancel gate (reset at the top of each placement visit).
		bool placeAnywhereRan;
		bool placeAnywhereComplete;
		bool placeAnywhereFound;
		int placeAnywhereTestedTotal;
		bool placeAnywhereFinalWinner;
		bool placeAnywhereLastResort; // CRAWL-LASTRESORT-01: the winner is on a planned crawl cell, because there is no other legal one
		int placeAnywherePass;
		bool placeAnywhereKnobsResolved;
		IBotLearnedKnobs placeAnywhereKnobs;
#if CAMEO_DEV_LOGGING
		string placeAnywhereStepPhase;
		bool placeAnywhereStepRebuiltDomain;
		int placeAnywhereStepBudget;
		int placeAnywhereStepTested;
		BbPlaceStepStamp placeStepStamp;
#endif

		sealed class UnrestrictedPass
		{
			public PlaceAnywhereCA.Rect[] Domain;
			public PlaceAnywhereCA.Cursor Cursor;
			public int Tested;
			public readonly PlaceAnywhereCA.LastResort LastResort = new();
			public bool ObjectiveReleased;
			public bool ObjectiveHoldLogged;
			public int ObjectiveRetryAt;
			public int ObjectiveBuildingRevision;
		}

		// One revision per owner: enemy/allied/neutral events cannot wake another
		// player's retry or reveal that a hidden building changed.
		internal sealed class ObjectiveRevisionBook<T> where T : class
		{
			readonly Dictionary<T, int> revisions = new();

			internal int For(T owner) => owner != null && revisions.TryGetValue(owner, out var value) ? value : 0;

			internal void Changed(T owner, bool isBuildingOrProvider)
			{
				if (owner != null && isBuildingOrProvider)
					revisions[owner] = For(owner) + 1;
			}
		}

		sealed class ObjectiveBuildingChanges
		{
			readonly ObjectiveRevisionBook<Player> revisions = new();

			public ObjectiveBuildingChanges(World world)
			{
				world.ActorAdded += Changed;
				world.ActorRemoved += Changed;
			}

			void Changed(Actor actor)
			{
				revisions.Changed(actor.Owner,
					actor.Info.HasTraitInfo<BuildingInfo>() || actor.Info.HasTraitInfo<GivesBuildableAreaInfo>());
			}

			public int RevisionFor(Player owner) => revisions.For(owner);
		}

		static readonly ConditionalWeakTable<World, ObjectiveBuildingChanges> ObjectiveChanges = new();
		readonly ConditionalWeakTable<ProductionItem, UnrestrictedPass> unrestrictedPasses = new();

		int ObjectiveBuildingRevision() => ObjectiveChanges.GetValue(world, static w => new ObjectiveBuildingChanges(w)).RevisionFor(player);

		// Keep objective bans separate: a legacy saturation/refinery write must not
		// overwrite an active objective ban for the same type.
		readonly Dictionary<string, (int Until, int Revision)> objectiveTypeBans = new();

		internal static void RecordObjectiveTypeBan(Dictionary<string, (int Until, int Revision)> bans,
			string item, int until, int revision) => bans[item] = (until, revision);

		internal static bool ObjectiveTypeBanActiveFor(Dictionary<string, (int Until, int Revision)> bans,
			string item, int now, int revision) =>
			bans.TryGetValue(item, out var ban) && !ObjectiveRetryDue(now, ban.Until, revision, ban.Revision);

		internal bool ObjectiveTypeBanActive(string item) =>
			ObjectiveTypeBanActiveFor(objectiveTypeBans, item, world.WorldTick, ObjectiveBuildingRevision());

		internal static bool ObjectiveRetryDue(int now, int at, int revision, int priorRevision) =>
			now >= at || revision != priorRevision;

		bool ObjectiveWaitingForSpace(ProductionItem item) => ResumingReleasedObjective(item)
			&& unrestrictedPasses.TryGetValue(item, out var pass) && pass.ObjectiveHoldLogged && pass.Domain == null
			&& !ObjectiveRetryDue(world.WorldTick, pass.ObjectiveRetryAt, ObjectiveBuildingRevision(), pass.ObjectiveBuildingRevision);

		bool ResumingReleasedObjective(ProductionItem item)
		{
			if (!unrestrictedPasses.TryGetValue(item, out var pass) || !pass.ObjectiveReleased)
				return false;

			if (item.Done && ReferenceEquals(item.Queue.CurrentItem(), item))
				return true;

			unrestrictedPasses.Remove(item);
			return false;
		}

		// Set while ChooseBuildLocation is called again after a front/back Hold: the advisor ranks, it never vetoes.
		bool bypassFrontBackHold;

		// PLACE-ANYWHERE-02 (ChatGPT S10 review R_CHATGPT_S10_FABLE_01 A1, A2 and triage row 3; row place_anywhere_02): the search domain is the engine's own domain.
		// Row off = PLACE-ANYWHERE-01 as it was (own providers only, no map rectangle, a finished pass is final).
		// Not in scope: a plug and a deferring law refinery are not searched (their own paths and protection rules stand).
		AblationLatch ablatePlaceAnywhere02;
		bool PlaceAnywhere02On => PlaceAnywhereOn && baseBuilder.PlaceAnywhereFullDomainArmed && !ablatePlaceAnywhere02.Off(player, AblationIds.PlaceAnywhere02);
		long placeAnywhereSignature;
		int placeAnywhereRestarts;
		ProductionItem crawlPassItem;
		bool crawlPassRejected;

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
			placeAnywhereFinalWinner = false;
			placeAnywhereLastResort = false;
			placeGapReason = null;
		}

		bool UsesReleasedRefineryPlacement(ProductionQueue queue, ProductionItem item) =>
			baseBuilder.RefinerySearchReleased(item)
			&& (baseBuilder.RefineryLawProvider() is not { } law
				|| !law.RefineryHandoffField(law.RefineryHandoffYard(queue.Actor.ActorID, out _)).HasValue);

		bool PlaceReleasedRefinery(IBot bot, ProductionQueue queue, ProductionItem item)
		{
			if (baseBuilder.RefPlacementMarkLive(item))
			{
				DropPendingAnywhere(queue);
				return false;
			}

			PlaceAnywhereReset();
			NoteRefineryGapPhase(null);
			defenseMaskActive = false;
			if (RefineryGapFallbackCancelDue(item)
				&& TryCancelRefineryGapDeadline(bot, queue, item,
					RefineryGapFallbackHardTimeout(item) ? "whole_area_release_deadline" : "whole_area_no_site", RefineryGapFallbackHardTimeout(item)))
				return false;

			var gapOn = RefineryGapOn(item);
			var deadlineGapOn = gapOn && RefineryGapDeadlineOn;
			var fallbackOn = RefineryGapFallbackOn(item);
			if (deadlineGapOn && refineryGapStepTick == world.WorldTick)
			{
				KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);
				return false;
			}

			if (!deadlineGapOn && (paStepTick == world.WorldTick || DeferPlaceAnywhereStep(queue)))
			{
				KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);
				return false;
			}

			var actorInfo = world.Map.Rules.Actors[item.Item];
			CPos? candidate = null;
			var variant = 0;
			var source = "released_pa";
			if (!fallbackOn && RankReady(queue, item, actorInfo, true, false, ref candidate, ref variant, ref source, out _))
			{
				KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);
				return false;
			}

			// REFINERY-GAP-01: a ranked site that serves no field waits for the gap search below.
			if (candidate is CPos ranked && (ServedOnRelease(item, ranked) || !gapOn && !fallbackOn))
			{
				DropPendingAnywhere(queue);
				EmitEpisodePlacement(bot, queue, item, ranked, null, null, RefineryPlacedVia.None, refreshBuildings: false);
				return true;
			}

			if (paStepTick == world.WorldTick && !deadlineGapOn)
			{
				KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);
				return false;
			}

#if CAMEO_DEV_LOGGING
			var paWatch = System.Diagnostics.Stopwatch.StartNew();
#endif
			if (gapOn)
			{
				if (deadlineGapOn)
					refineryGapStepTick = world.WorldTick;
				var near = RefineryGapStep(queue, item, actorInfo);
#if CAMEO_DEV_LOGGING
				PlaceAnywhereStepLog(item.Item, paWatch.Elapsed.TotalMilliseconds);
#endif
				if (near is CPos nearest)
				{
					var deadlineBest = refineryGapPasses.TryGetValue(item, out var gapPass) && gapPass.DeadlineBest;
					if (deadlineGapOn)
						RefineryGapDeadlineLog(item, "gap", deadlineBest ? "placed_best_at_deadline" : "placed_gap_site", nearest);
					
					DropPendingAnywhere(queue);
					EmitEpisodePlacement(bot, queue, item, nearest, null, null, RefineryPlacedVia.None, refreshBuildings: false);
					return true;
				}

				if (RefineryGapFallbackCancelDue(item)
					&& TryCancelRefineryGapDeadline(bot, queue, item,
						RefineryGapFallbackHardTimeout(item) ? "whole_area_release_deadline" : "whole_area_no_site", RefineryGapFallbackHardTimeout(item)))
					return false;

				KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);
				return false;
			}

			RefineryGapPass fallback = null;
			if (fallbackOn && refineryGapPasses.TryGetValue(item, out fallback))
				fallback.FallbackVisits++;

			var step = fallbackOn
				? fallback.FallbackComplete ? (Cell: (CPos?)null, Complete: true)
					: PlaceAnywhereSearch(item, actorInfo, queue.Actor, refineryReleased: true,
						budgetMultiplier: RefineryGapDeadlineCA.WholeAreaBudgetMultiplier)
				: PlaceAnywhereSearch(item, actorInfo, queue.Actor, refineryReleased: true);
#if CAMEO_DEV_LOGGING
			PlaceAnywhereStepLog(item.Item, paWatch.Elapsed.TotalMilliseconds);
#endif
			if (step.Cell is { } site)
			{
				if (fallbackOn)
					RefineryGapDeadlineLog(item, "whole_area", "placed_whole_area_site", site);
				DropPendingAnywhere(queue);
				EmitEpisodePlacement(bot, queue, item, site, null, null, RefineryPlacedVia.None, refreshBuildings: false);
				return true;
			}

			if (fallbackOn)
			{
				if (step.Complete && fallback != null)
					fallback.FallbackComplete = true;

				if (RefineryGapFallbackCancelDue(item)
					&& TryCancelRefineryGapDeadline(bot, queue, item,
						RefineryGapFallbackHardTimeout(item) ? "whole_area_release_deadline" : "whole_area_no_site", RefineryGapFallbackHardTimeout(item)))
					return false;

				KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);
				return false;
			}

			if (step.Complete)
			{
				// Yield the pending lane after a negative pass. The paid item remains READY.
				DropPendingAnywhere(queue);
			}
			else
				KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);

			return false;
		}

		// The engine's part of a PlaceAnywhere cell test, in its own method so DEV can time it as the placement check (BB-SWEEP-SPLIT-01).
		bool EngineLegal(CPos cell, ActorInfo actorInfo, BuildingInfo bi, Actor producer)
		{
#if CAMEO_DEV_LOGGING
			using var bbCheck = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.Check);
#endif
			return world.Map.Contains(cell) && world.CanPlaceBuilding(cell, actorInfo, bi, null)
				&& bi.IsCloseEnoughToBase(world, player, actorInfo, producer, cell);
		}

		// One bounded visit of the whole-area search for a READY building. Found = the cell to place at; otherwise Complete says whether the pass ran to its end
		// (no legal cell anywhere in our buildable area) or only used up this visit's budget (the building stays READY and the next visit resumes).
		(CPos? Cell, bool Complete) PlaceAnywhereSearch(ProductionItem item, ActorInfo actorInfo, Actor producer, bool refineryReleased = false,
			IReadOnlySet<CPos> objectivePlan = null, IBotFrontDefenseObjectiveProvider objectiveProvider = null, int budgetMultiplier = 1)
		{
#if CAMEO_DEV_LOGGING
			using var bbStep = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.SearchAnywhere);
			placeStepStamp = BbPlaceStepStamp.Now();
#endif
			placeAnywhereRan = true;
			NotePlaceAnywhereStep();
#if CAMEO_DEV_LOGGING
			placeAnywhereStepBudget = 0;
			placeAnywhereStepPhase = null;
			placeAnywhereStepRebuiltDomain = false;
			placeAnywhereStepTested = 0;
#endif
			var bi = actorInfo.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null)
			{
				placeAnywhereComplete = true;
				return (null, true);
			}

			var budget = (int)Math.Min(int.MaxValue, (long)CrawlGrant() * Math.Max(1, budgetMultiplier));
#if CAMEO_DEV_LOGGING
			placeAnywhereStepBudget = budget;
			placeAnywhereStepPhase = "preferred";
#endif

			if (unrestrictedPasses.TryGetValue(item, out var unrestricted))
			{
				if (unrestricted.ObjectiveReleased && unrestricted.Domain == null)
				{
					if (!ObjectiveRetryDue(world.WorldTick, unrestricted.ObjectiveRetryAt, ObjectiveBuildingRevision(), unrestricted.ObjectiveBuildingRevision))
						return (null, false);

					RebuildReleasedObjectiveDomain(unrestricted, actorInfo, bi);
				}

				if (unrestricted.Domain != null)
					return ScanUnrestricted(item, actorInfo, bi, producer, unrestricted, budget, objectivePlan, objectiveProvider);
			}

			// A pass not visited for 600 ticks is stale (the item left and came back): it restarts.
			if (placeAnywhereItem != item || placeAnywhereRects == null || world.WorldTick - placeAnywhereLastTick > 600)
			{
#if CAMEO_DEV_LOGGING
				placeAnywhereStepRebuiltDomain = true;
#endif
				// PLACE-ANYWHERE-02: the restart count belongs to one item's run of visits; another item, or the same one after a long gap, starts at 0.
				if (placeAnywhereItem != item || world.WorldTick - placeAnywhereLastTick > 600)
					placeAnywhereRestarts = 0;
				if (placeAnywhereItem != item || world.WorldTick - placeAnywhereLastTick > 600)
					placeGapPhase = 0;

				placeAnywhereItem = item;
				crawlPassRejected = false;
				if (!defenseMaskActive)
					crawlPassItem = null;
				placeAnywhereCursor = default;
				placeAnywhereSeen = new HashSet<CPos>();
				placeAnywhereTested = 0;
				var rba = actorInfo.TraitInfoOrDefault<RequiresBuildableAreaInfo>();
				var adjacent = rba?.Adjacent ?? 2;
				var baseCenter = baseBuilder.GetBaseCenterForActor(actorInfo);

				// PLACE-ANYWHERE-GAP-01: the pass's fragile class, base centre and enemy anchor (the rear is read from them). The phase is the pass's, not the restart's.
				placeGapFragile = (PlaceGapOn || refineryReleased) && baseBuilder.IsFragileType(item.Item);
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

				placeAnywhereProviderRectCount = rects.Count;

				// PLACE-ANYWHERE-02 (A1): an item with no RequiresBuildableArea is legal on any map cell for the engine, so its pass ends with the whole map (the legality test below still decides every cell).
				if ((placeGapFragile && placeGapPhase == 1) || PlaceAnywhereCA.NeedsMapRect(PlaceAnywhere02On, rba != null))
				{
					var bounds = world.Map.Bounds;
					rects.Add(new PlaceAnywhereCA.Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
				}

				placeAnywhereRects = rects.ToArray();
			}

			placeAnywhereLastTick = world.WorldTick;
			var step = LostCellLinkCA.Scan(placeAnywhereRects, placeAnywhereCursor, budget, placeAnywhereSeen,
				!refineryReleased && !defenseMaskActive && PreferUnlost(actorInfo) ? LostHere : null,
				cell => EngineLegal(cell, actorInfo, bi, producer)
					&& !baseBuilder.PlacementMasked(item.Item, cell)
					&& !BaseBuilderBotModuleCA.CrawlFootprintBlocked(objectivePlan, bi, cell)
					&& PlaceAnywhereGapOk(actorInfo, bi, cell)
					&& FragileRearWideAllows(item, actorInfo, cell));

#if CAMEO_DEV_LOGGING
			placeAnywhereStepPhase = placeGapPhase == 1 ? "rear" : "preferred";
			placeAnywhereStepTested = step.Tested;
#endif
			placeAnywhereCursor = step.Next;
			placeAnywhereTested += step.Tested;
			placeAnywhereTestedTotal = placeAnywhereTested;

			// A temporary crawl reservation is not evidence of saturation. Carry the
			// rejection across cursor yields, then grant a fresh pass on a later visit.
			if (objectivePlan == null && !PlaceGapOn && !refineryReleased && RestartAfterCrawlMask(step, defenseMaskActive, crawlPassRejected))
			{
				placeAnywhereRects = null;
				placeAnywhereComplete = false;
				placeAnywhereFound = false;
				placeGapPhase = 0;
				crawlPassRejected = false;
				return (null, false);
			}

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

			if (step.Complete && step.Found == null && (PlaceGapOn || refineryReleased || objectivePlan != null || ResumingReleasedObjective(item)))
			{
				BeginUnrestricted(item, actorInfo, placeGapFragile ? "rear" : "spacing");
				return (null, false);
			}

			placeAnywhereFound = step.Found != null;
			placeAnywhereComplete = step.Complete || step.Found != null;
			placeGapReason = PlaceGapOn && step.Found != null ? PlaceGapReasonFor(step.Found.Value, placeGapFragile && placeGapPhase == 1) : null;

			// A completed preferred pass or a winner frees the preferred cursor.
			if (step.Found != null || step.Complete)
			{
				crawlPassItem = null;
				crawlPassRejected = false;
				placeAnywhereRects = null;
				placeGapPhase = 0;
			}

			return (step.Found, step.Complete);
		}

		void BeginUnrestricted(ProductionItem item, ActorInfo actorInfo, string reason)
		{
			// Preserve the provider order used by the preferred pass. A map rectangle is
			// only needed when the engine permits placement without any provider.
			var rects = placeAnywhereRects.Take(placeAnywhereProviderRectCount).ToList();
			if (!actorInfo.HasTraitInfo<RequiresBuildableAreaInfo>())
			{
				var bounds = world.Map.Bounds;
				rects.Add(new PlaceAnywhereCA.Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
			}

			var first = !unrestrictedPasses.TryGetValue(item, out var pass);
			if (first)
			{
				pass = new UnrestrictedPass();
				unrestrictedPasses.Add(item, pass);
			}

			pass.Domain = rects.ToArray();
			pass.Cursor = default;
			pass.Tested = 0;
			pass.LastResort.Reset();
			placeAnywhereRects = null;
			placeGapPhase = 0;
			crawlPassRejected = false;
			placeAnywhereComplete = false;
			placeAnywhereFound = false;
			if (first)
				LogUnrestricted(item.Item, reason);
		}

		void RebuildReleasedObjectiveDomain(UnrestrictedPass pass, ActorInfo actorInfo, BuildingInfo bi)
		{
			var rba = actorInfo.TraitInfoOrDefault<RequiresBuildableAreaInfo>();
			var center = baseBuilder.GetBaseCenterForActor(actorInfo);
			var rects = new List<PlaceAnywhereCA.Rect>();
			foreach (var provider in PlaceAnywhereProviders().OrderBy(a => (a.Location - center).LengthSquared).ThenBy(a => a.ActorID))
			{
				var dims = provider.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
				rects.Add(PlaceAnywhereCA.CandidateRect(provider.Location.X, provider.Location.Y, dims.X, dims.Y,
					bi.Dimensions.X, bi.Dimensions.Y, rba?.Adjacent ?? 2));
			}

			if (rba == null)
			{
				var bounds = world.Map.Bounds;
				rects.Add(new PlaceAnywhereCA.Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
			}

			pass.Domain = rects.ToArray();
			pass.Cursor = default;
			pass.Tested = 0;
			pass.LastResort.Reset();
		}

		(CPos? Cell, bool Complete) ScanUnrestricted(ProductionItem item, ActorInfo actorInfo, BuildingInfo bi, Actor producer, UnrestrictedPass pass, int budget,
			IReadOnlySet<CPos> objectivePlan, IBotFrontDefenseObjectiveProvider objectiveProvider)
		{
			// CRAWL-LASTRESORT-01: for every defence the planned crawl cells come last here. For a claimed front objective they are not used at all.
			var law = objectiveProvider as IBotExpansionTargetProvider
				?? (defenseMaskActive ? defenseProvider : pass.ObjectiveReleased ? baseBuilder.RefineryLawProvider() : null);
			var plan = objectivePlan ?? law?.CrawlPlannedFootprintCells;
			bool Legal(CPos cell) => EngineLegal(cell, actorInfo, bi, producer) && !baseBuilder.PlacementMasked(item.Item, cell)
				&& FragileRearWideAllows(item, actorInfo, cell);
			bool Planned(CPos cell) => BaseBuilderBotModuleCA.CrawlFootprintBlocked(plan, bi, cell);
			FrontDefenseObjective? claim = null;
			if (objectiveProvider?.TryGetClaimedFrontDefense(producer, item.Item, out var claimed) == true)
				claim = claimed;

			var key = new PlaceAnywhereCA.PassKey(item, bi, claim, law?.CrawlPlanRevision ?? 0);
			var step = pass.LastResort.Scan(pass.Domain, pass.Cursor, budget, Legal, Planned, key);
#if CAMEO_DEV_LOGGING
			placeAnywhereStepPhase = "unrestricted";
			placeAnywhereStepTested = step.Tested;
#endif
			pass.Tested += step.Tested;
			placeAnywhereTestedTotal = pass.Tested;
			if ((pass.LastResort.ClaimSpent || ReleaseObjectiveAfterPass(step, objectivePlan != null))
				&& objectiveProvider?.ReleaseFrontDefensePlacement(producer, item) == true)
			{
				// Reuse the same domain from its start. The next grant runs the ordinary final pass.
				pass.Cursor = default;
				pass.ObjectiveReleased = true;
				if (pass.LastResort.ClaimSpent)
					LogUnrestricted(item.Item, "objective_search_spent");

				return (null, false);
			}

			if (pass.ObjectiveReleased && step.Complete && step.Found == null)
			{
				pass.Domain = null;
				pass.Cursor = default;
				pass.ObjectiveRetryAt = world.WorldTick + Math.Max(1, baseBuilder.Info.StructureProductionResumeDelay);
				pass.ObjectiveBuildingRevision = ObjectiveBuildingRevision();
				RecordObjectiveTypeBan(objectiveTypeBans, item.Item,
					world.WorldTick + Math.Max(1, baseBuilder.Info.NoSpaceBanTicks), pass.ObjectiveBuildingRevision);
				if (!pass.ObjectiveHoldLogged)
				{
					pass.ObjectiveHoldLogged = true;
					if (baseBuilder.RefineryLawProvider() is IBotFrontDefenseObjectiveProvider cover)
						cover.HoldReleasedFrontDefense(item);
#if CAMEO_DEV_LOGGING
					PlaceAnywhereLog("no_legal_space", item.Item, null, true);
#endif
				}

				return (null, false);
			}

			placeAnywhereFound = step.Found != null;
			placeAnywhereComplete = step.Complete || placeAnywhereFound;
			placeAnywhereFinalWinner = placeAnywhereFound;
			placeAnywhereLastResort = objectivePlan == null && step.Found is CPos winner && Planned(winner);
			placeAnywherePass = pass.LastResort.Pass;
			pass.Cursor = step.Complete ? default : step.Next;
			if (step.Complete)
				pass.Domain = null;

			return (step.Found, step.Complete);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void LogUnrestricted(string item, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions is { Enabled: true } sink)
				sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
					.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "pa_final_pass").Str("item", item).Str("reason", reason));
#endif
		}

		internal static bool ReleaseObjectiveAfterPass(PlaceAnywhereCA.Step step, bool objectiveMask) =>
			objectiveMask && step.Complete && step.Found == null;

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void LogCrawlLastResort(string item, CPos cell, bool objective)
		{
#if CAMEO_DEV_LOGGING
			if (world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions is { Enabled: true } sink)
				sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
					.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "crawl_waste")
					.Str("item", item).Int("x", cell.X).Int("y", cell.Y).Int("pass", placeAnywherePass)
					.Str("reason", objective ? "objective_no_unplanned_legal_cell" : "defence_no_unplanned_legal_cell"));
#endif
		}

		internal static bool RestartAfterCrawlMask(PlaceAnywhereCA.Step step, bool active, bool rejected) =>
			active && rejected && step.Complete && step.Found == null;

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
			if (placeAnywhereFinalWinner)
				line.Int("pass", placeAnywherePass);

			sink.Commit(line);
		}
	}
}
