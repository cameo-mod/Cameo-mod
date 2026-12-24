#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using CAAIUtils = OpenRA.Mods.CA.AIUtils;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// G-REF-2 (M1-b, G_REF_2_DESIGN_02 e57af5aa; absorbs CRAWL-REGRESS-01 FX1 + FX3 + FX7): the planner holds the ONE flush owner (<see cref="RefineryFlushSites"/>) and its three
	/// readers: the claim filter (ClaimOrder's noFlushSite), the in-reach park (CrawlLinkInReachParks) and the law placer (RefineryFlushVerdictFor). Plus the placement-only
	/// link carry. One yaml flag, RefineryFlushOwner: off in code (the old paths exactly, no carry), armed in ai.yaml.
	/// </summary>
	public partial class ExpansionPlannerBotModule
	{
		readonly RefineryFlushSites flushSites = new();
		readonly List<CPos> flushChangedCells = new();
		readonly List<CPos> flushNearScratch = new();
		readonly RefineryFlushNear flushNear = new();
		readonly HashSet<long> flushStepped = new();
		int flushPreparesLeft;
#if CAMEO_DEV_LOGGING
		// G-REF-2 defect (2) DEV telemetry: this replan's time in Prepare (zones, candidate domain) and in Step (the static tests), in Stopwatch ticks.
		long flushPrepareTicks;
		long flushStepTicks;
		int flushEmptyDev;
		int flushEmptyLastDev;
		(long Key, int Cells, int Near) flushEmptyFirstDev;
#endif
		readonly HashSet<int> flushTouchingParked = new();
		bool flushEmptyArmed;
		readonly Dictionary<int, CPos> flushTargetCentres = new();
		bool flushChangedAll;
		bool flushHooked;
		IResourceLayer flushResourceEvents;
		HashSet<string> flushRefineryTypes;
		string flushRequestedType;
		ActorInfo flushActorInfo;
		BuildingInfo flushBi;
		List<WVec> flushDockOffsets;
		int flushReadRadius;
		int flushNearMargin;
		int flushAdjacent;
		BuildingInfluence flushInfluence;

		// FX3 carry state.
		string lastAdmittedLink;
		int lastAdmittedLinkTarget = -1;
		string carriedLinkBuilding;

		bool RefineryFlushOn => Info.RefineryFlushOwner && LawActive;

		void HookRefineryFlush(ExpansionPlannerBotModuleInfo info)
		{
			if (!info.RefineryFlushOwner)
				return;

			flushHooked = true;
			world.ActorAdded += FlushActorChanged;
			world.ActorRemoved += FlushActorChanged;

			// Fable K1 (review 0d870e7b): the static test's dock rule reads the resource layer, so a resource cell that EMPTIES is a static change too.
			flushResourceEvents = world.WorldActor.TraitOrDefault<IResourceLayer>();
			if (flushResourceEvents != null)
				flushResourceEvents.CellChanged += FlushResourceChanged;
		}

		void UnhookRefineryFlush()
		{
			if (flushHooked)
			{
				world.ActorAdded -= FlushActorChanged;
				world.ActorRemoved -= FlushActorChanged;
				if (flushResourceEvents != null)
					flushResourceEvents.CellChanged -= FlushResourceChanged;
			}

			flushResourceEvents = null;
			flushHooked = false;
		}

		// A cell whose resource is gone (type null: ResourceLayer.cs:270, :304) can free a dock that sat on ore: re-test the candidates around it. Growth (a non-null type)
		// is ignored here: a cell the ore covers again fails the placer's NOW test, which hands it back for a static re-test.
		void FlushResourceChanged(CPos cell, string type)
		{
			if (type != null || flushChangedAll)
				return;

			flushChangedCells.Add(cell);
			if (flushChangedCells.Count > RefineryFlushSites.MaxChangedCells)
			{
				flushChangedAll = true;
				flushChangedCells.Clear();
			}
		}

		// The static key (design 02, Orchestrator condition): only a static occupant added or removed changes a verdict. A moving actor never does; a refinery anywhere moves
		// the spacing tier and the zone cap, so every field rescans. Fog: enemy structures are seen here as CanPlaceBuilding sees them (Fable C4, class comment).
		void FlushActorChanged(Actor a)
		{
			if (flushChangedAll || a.OccupiesSpace == null)
				return;

			var bi = a.Info.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null && a.Info.HasTraitInfo<IMoveInfo>())
				return;

			if (flushRefineryTypes != null && flushRefineryTypes.Contains(a.Info.Name))
			{
				flushChangedAll = true;
				flushChangedCells.Clear();
				return;
			}

			if (bi != null)
			{
				foreach (var t in bi.Tiles(a.Location))
					flushChangedCells.Add(t);
			}
			else
			{
				foreach (var (cell, _) in a.OccupiesSpace.OccupiedCells())
					flushChangedCells.Add(cell);
			}

			if (flushChangedCells.Count > RefineryFlushSites.MaxChangedCells)
			{
				flushChangedAll = true;
				flushChangedCells.Clear();
			}
		}

		// REFINERY-FIRST-01 (row ref_flush_empty_01), the cause of the empty scans: a crawl target's index counts the resource map's fields, but the scan is kept per law field
		// (the map-true components, another list; LinkTargetEdge says so). Armed, the target's scan is the law field nearest its centre, the pick its edge uses. Off = build 3.
		long FlushFieldKey(int targetIndex) => RefineryFlushSites.Key(0, FlushLawField(targetIndex));

		int FlushLawField(int targetIndex)
		{
			if (!flushEmptyArmed || !flushTargetCentres.TryGetValue(targetIndex, out var centre))
				return targetIndex;

			var nearest = NearestLawField(fields, centre);
			return nearest >= 0 ? nearest : targetIndex;
		}

		/// <summary>The index of the law field whose centre is nearest `centre` (the first of equals, as LinkTargetEdge picks); -1 without fields.</summary>
		internal static int NearestLawField(IReadOnlyList<RefineryField> fields, CPos centre)
		{
			var best = -1;
			var bestD = int.MaxValue;
			if (fields != null)
				for (var i = 0; i < fields.Count; i++)
				{
					var d = (fields[i].Center - centre).LengthSquared;
					if (d < bestD)
					{
						bestD = d;
						best = i;
					}
				}

			return best;
		}

		// The claim ids are zone ids while REF-DEMAND zones are active, else the field ids themselves (one entry serves both readers then).
		long FlushClaimKey(int claimFieldId) => RefineryFlushSites.Key(zonesActive ? 1 : 0, claimFieldId);

		bool EnsureFlushType()
		{
			var builder = baseBuilders?.FirstOrDefault(b => b.IsTraitEnabled());
			if (builder == null)
				return false;

			flushRefineryTypes ??= new HashSet<string>(builder.Info.RefineryTypes);
			var type = flushRequestedType ?? flushSites.RefineryType ?? FirstQueueRefineryType();
			if (type == null || !world.Map.Rules.Actors.TryGetValue(type, out var ai))
				return false;

			var bi = ai.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null)
				return false;

			// The adjacency is RequiresBuildableArea's (engine f63eb0d6). A refinery without it may be placed anywhere: no flush domain is defined, so the owner stays
			// out (every reader reads Pending = the old paths).
			var rba = ai.TraitInfoOrDefault<RequiresBuildableAreaInfo>();
			if (rba == null)
				return false;

			if (flushSites.UseType(type, bi.Tiles(CPos.Zero).Select(t => new CVec(t.X, t.Y))) || flushActorInfo == null)
			{
				flushActorInfo = ai;
				flushBi = bi;
				flushDockOffsets = ai.TraitInfos<DockHostInfo>().Select(d => d.DockOffset).DefaultIfEmpty(WVec.Zero).ToList();
				var dockReach = flushDockOffsets.Max(o => (int)(o.Length / 1024) + 1);
				var extent = FootprintExtent(bi);

				// The FallbackSnapshot read radius: footprint + max(Adjacent, dock reach) + 2.
				flushAdjacent = rba.Adjacent;
				flushReadRadius = extent + Math.Max(flushAdjacent, dockReach) + 2;
				flushNearMargin = 2 + 2 * extent + flushAdjacent;
			}

			flushInfluence ??= world.WorldActor.Trait<BuildingInfluence>();
			resourceLayer ??= world.WorldActor.TraitOrDefault<IResourceLayer>();
			return true;
		}

		// Until the placer names its refinery, the first refinery type an own building queue offers (all items, prerequisites aside).
		string FirstQueueRefineryType()
		{
			foreach (var queue in BuildingQueueTypes().SelectMany(t => CAAIUtils.FindQueues(player, t)))
				foreach (var item in queue.AllItems())
					if (flushRefineryTypes.Contains(item.Name))
						return item.Name;

			return null;
		}

		int FlushSpacingTier(CPos topLeft) =>
			RefDemandArmed && ActiveSpacing > 0 ? SpacingTierAt(topLeft) : RefineryDemand.SpacingAllowed;

		/// <summary>
		/// The owner's pass, once per replan before the claim order is rebuilt: apply the static changes since the last pass, then step the scans under the shared budget —
		/// the crawl target's field first, then the fields of the last claim order, then every other field near the frontier.
		/// </summary>
		void RefineryFlushReplan(List<CPos> buildingTiles)
		{
			if (!RefineryFlushOn || !EnsureFlushType())
				return;

			// REFINERY-FIRST-01 (row ref_flush_empty_01): the target's scan uses its law field, and a None from an empty candidate list reads Pending for every reader.
			flushEmptyArmed = baseBuilders?.FirstOrDefault(t => t.IsTraitEnabled())?.RefFlushEmptyArmed == true;
			flushSites.EmptyIsPending = flushEmptyArmed;

#if CAMEO_DEV_LOGGING
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			flushPrepareTicks = 0;
			flushStepTicks = 0;
			flushEmptyDev = 0;
			var changed = flushChangedAll ? -1 : flushChangedCells.Count;
#endif
			flushSites.BeginReplan();
			if (flushChangedAll)
				flushSites.InvalidateAll();
			else
				flushSites.Invalidate(flushChangedCells, flushReadRadius);

			flushChangedAll = false;
			flushChangedCells.Clear();
			flushStepped.Clear();
			flushPreparesLeft = RefineryFlushSites.PreparesPerReplan;
			flushNear.UseTiles(buildingTiles);

			var budget = RefineryFlushSites.ChecksPerReplan;

			// REF-SITE-PROTECT-01 (row ref_site_protect_01): a field in demand that waits for its refinery gets its scan first, before the crawl target and the fields without demand.
			if (RefSiteDemandFirst)
				for (var a = 0; a < anchorFieldIds.Length; a++)
					if (RefSiteWaits(a, world.WorldTick))
						budget -= FlushPrepareAndStepClaim(anchorFieldIds[a], buildingTiles, budget);

			// The target's scan runs on its law field (FlushLawField); the centre is remembered so the park loop and the readers of later ticks find the same entry.
			if (Target is FieldScore target)
			{
				flushTargetCentres[target.Index] = target.Center;
				var lawField = FlushLawField(target.Index);
				if (lawField >= 0 && lawField < fields.Count)
					budget -= FlushPrepareAndStep(FlushFieldKey(target.Index), fields[lawField].Cells, buildingTiles, budget);
			}

			foreach (var a in keptClaimOrder)
				if (a < anchorFieldIds.Length)
					budget -= FlushPrepareAndStepClaim(anchorFieldIds[a], buildingTiles, budget);

			for (var a = 0; a < anchorFieldIds.Length; a++)
				budget -= FlushPrepareAndStepClaim(anchorFieldIds[a], buildingTiles, budget);

			// N1: a None + touching park ends as soon as that field's verdict is Placeable (a static change), not only when its 3000 ticks run out.
			if (flushTouchingParked.Count > 0)
			{
				List<int> cleared = null;
				foreach (var f in flushTouchingParked)
				{
					var parked = crawlParkedUntil.TryGetValue(f, out var until) && until > world.WorldTick;
					if (!parked || flushSites.Verdict(FlushFieldKey(f), out _) == RefineryFlushVerdict.Placeable)
						(cleared ??= new List<int>()).Add(f);
				}

				if (cleared != null)
					foreach (var f in cleared)
					{
						flushTouchingParked.Remove(f);
						if (flushSites.Verdict(FlushFieldKey(f), out _) == RefineryFlushVerdict.Placeable)
							crawlParkedUntil.Remove(f);
					}
			}

#if CAMEO_DEV_LOGGING
			// N2 + C5: the per-replan cost of the whole owner pass for this bot (static changes applied, tests run), and the target field's state.
			var micros = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000000 / System.Diagnostics.Stopwatch.Frequency;
			var used = RefineryFlushSites.ChecksPerReplan - budget;
			var prepareUs = flushPrepareTicks * 1000000 / System.Diagnostics.Stopwatch.Frequency;
			var stepUs = flushStepTicks * 1000000 / System.Diagnostics.Stopwatch.Frequency;
			// Include unchanged and zero-probe passes. One row per enabled replan.
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
			{
				var t = Target?.Index ?? -1;
				var tv = t >= 0 ? flushSites.Verdict(FlushFieldKey(t), out _) : RefineryFlushVerdict.Pending;
				var ts = t >= 0 ? flushSites.Stats(FlushFieldKey(t)) : default;
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} G-REF-2 flush_pass {micros}us prepare_us {prepareUs} step_us {stepUs} tests {used} changed {(changed < 0 ? "all" : changed.ToString())} fields {flushSites.EntryCount} target {t} verdict {tv} candidates {ts.Candidates} tested {ts.Tested} replans_without_verdict {ts.ReplansWithoutVerdict} rescans {ts.Rescans} at tick {world.WorldTick}");

				// REFINERY-FIRST-01 (row ref_flush_empty_01): at most one row per pass, and only when the number of fields near the frontier with no candidate at all changes.
				if (flushEmptyDev != flushEmptyLastDev)
				{
					flushEmptyLastDev = flushEmptyDev;
					Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} G-REF-2 empty_domain fields {flushEmptyDev} first_key {flushEmptyFirstDev.Key} field_cells {flushEmptyFirstDev.Cells} near_tiles {flushEmptyFirstDev.Near} adjacent {flushAdjacent} at tick {world.WorldTick}");
				}
			}
#endif
		}

		int FlushPrepareAndStepClaim(int claimFieldId, List<CPos> buildingTiles, int budget)
		{
			if (claimFieldId < 0 || claimFieldId >= fieldCellsById.Count)
				return 0;

			return FlushPrepareAndStep(FlushClaimKey(claimFieldId), fieldCellsById[claimFieldId], buildingTiles, budget);
		}

		int FlushPrepareAndStep(long key, IReadOnlyCollection<CPos> cells, List<CPos> buildingTiles, int budget)
		{
			if (cells == null || cells.Count == 0 || !flushStepped.Add(key))
				return 0;

			// PLANNER-FLUSH-COST-01: the near tiles and both keys are read again only when the field cells or the building tiles changed since the last replan.
			var near = flushNear.Read(key, cells, flushNearMargin);

			// A field far from every own buildable tile gets no entry: it reads Pending, today's behaviour (it is not in the claim reach either).
			if (near.Count == 0 && flushSites.Verdict(key, out _) == RefineryFlushVerdict.Pending && !flushSites.NeedsTests(key))
				return 0;

			// G-REF-2 defect (2): a rebuild (zones and candidates) runs at most PreparesPerReplan times per replan; a field past the budget keeps its last verdict and skips this replan.
			var cellsKey = near.CellsKey;
			var frontierKey = near.FrontierKey;
			if (flushSites.WouldRebuild(key, cellsKey, frontierKey))
			{
				if (flushPreparesLeft <= 0)
				{
					flushSites.Touch(key);
					return 0;
				}

				flushPreparesLeft--;

				// Only a rebuild reads the tiles themselves; without one Prepare returns on the equal keys.
				flushNearScratch.Clear();
				RefineryFlushSites.NearTiles(cells, buildingTiles, flushNearMargin, flushNearScratch);
			}

#if CAMEO_DEV_LOGGING
			var prepStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			flushSites.Prepare(key, cells, cellsKey, flushNearScratch, frontierKey, flushAdjacent);
#if CAMEO_DEV_LOGGING
			flushPrepareTicks += System.Diagnostics.Stopwatch.GetTimestamp() - prepStart;

			// REFINERY-FIRST-01 (row ref_flush_empty_01), DEV only: a field near the frontier with no candidate at all is counted; the pass writes one row when the count changes.
			if (near.Count > 0 && flushSites.Stats(key).Candidates == 0 && flushEmptyDev++ == 0)
				flushEmptyFirstDev = (key, cells.Count, near.Count);
#endif
			if (!flushSites.Zones(key, out var zone0, out var zone1))
				return 0;

			var valuable = resourceMap?.Info.ValuableResourceTypes;
#if CAMEO_DEV_LOGGING
			var stepStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var used = flushSites.Step(key, tl => BaseBuilderQueueEvalCA.RefineryFlushStaticTest(world, flushInfluence, player, resourceLayer, flushActorInfo, flushBi,
				flushDockOffsets, valuable, FlushSpacingTier, zone0, zone1, tl), Math.Max(0, budget));
#if CAMEO_DEV_LOGGING
			flushStepTicks += System.Diagnostics.Stopwatch.GetTimestamp() - stepStart;
#endif
			return used;
		}

		// Reader 3, the claim filter: a field whose finished verdict is None is not in reach (ClaimOrder noFlushSite), except a yard handoff field (EXP-REF-TXN farther tier).
		Func<int, bool> FlushNoSite() => RefineryFlushOn ? new Func<int, bool>(FlushClaimExcluded) : null;

		bool FlushClaimExcluded(int anchorIndex)
		{
			if (anchorIndex < 0 || anchorIndex >= anchorFieldIds.Length)
				return false;

			var verdict = flushSites.Verdict(FlushClaimKey(anchorFieldIds[anchorIndex]), out _);
			var handoff = verdict == RefineryFlushVerdict.None && ExpRefTxnOn
				&& yardRefineryHandoff.ReservedForOtherYard(ResourceFieldIdForAnchor(anchorIndex), uint.MaxValue);
			return RefineryFlushSites.ClaimExcluded(verdict, handoff);
		}

		// Reader 2, the in-reach park (called only when the target's edge is already in the claim reach): Continue = on to the route and the link; ParkPlaceable = the field is
		// reached (G_REF_2_PARK_ORPHAN_RCA_01 F1, the caller takes the shared reached step); ParkTouching = the no-advance park as before.
		RefineryFlushPark FlushInReachDecision(FieldScore target, int frontierSq)
		{
			flushTargetCentres[target.Index] = target.Center;
			var verdict = flushSites.Verdict(FlushFieldKey(target.Index), out var capped);
			var decision = RefineryFlushSites.ParkDecision(verdict, capped, frontierSq);
			if (decision == RefineryFlushPark.ParkTouching)
				flushTouchingParked.Add(target.Index);

#if CAMEO_DEV_LOGGING
			var stats = flushSites.Stats(FlushFieldKey(target.Index));
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} G-REF-2 in_reach field {target.Index} flush_verdict {verdict}{(capped ? " capped" : "")} candidates {stats.Candidates} tested {stats.Tested} frontier distSq {frontierSq} -> {decision} at tick {world.WorldTick}");
#endif
			return decision;
		}

		// Reader 1, the law placer (BaseBuilderQueueManagerCA.LawRefineryPlacement).
		RefineryFlushVerdict IBotExpansionTargetProvider.RefineryFlushVerdictFor(int claimFieldId, string actorType, List<RefineryFlushCell> legal, out bool capped)
		{
			capped = false;
			if (!RefineryFlushOn)
				return RefineryFlushVerdict.Pending;

			if (actorType != flushSites.RefineryType)
			{
				flushRequestedType = actorType;
				return RefineryFlushVerdict.Pending;
			}

			var key = FlushClaimKey(claimFieldId);
			var verdict = flushSites.Verdict(key, out capped);
			if (verdict == RefineryFlushVerdict.Placeable)
				flushSites.LegalCells(key, legal);

			return verdict;
		}

		void IBotExpansionTargetProvider.RefineryFlushNowFailed(int claimFieldId, CPos cell)
		{
			if (RefineryFlushOn)
				flushSites.InvalidateCell(FlushClaimKey(claimFieldId), cell);
		}

		// FX3: the placement-only carry, after the crawl want is decided. The want wins; the carry holds only for the target the link was admitted for, not parked, the goal
		// not released, and only while the item is still in an own queue (N3: the queue read happens only while a carry can hold).
		void UpdateLinkCarry()
		{
			carriedLinkBuilding = null;
			if (!RefineryFlushOn || !Info.DriveBaseCrawl)
			{
				lastAdmittedLink = null;
				lastAdmittedLinkTarget = -1;
				return;
			}

			var target = Target?.Index ?? -1;
			if (wantedLinkBuilding != null)
			{
				lastAdmittedLink = wantedLinkBuilding;
				lastAdmittedLinkTarget = target;
				return;
			}

			if (lastAdmittedLink == null)
				return;

			var parked = target >= 0 && crawlParkedUntil.TryGetValue(target, out var until) && until > world.WorldTick;
			var released = CrawlGoalCommitOn && crawlCommitIndex != target;
			var inFlight = false;
			if (lastAdmittedLinkTarget == target && !parked && !released)
			{
				foreach (var items in QueuedItemNamesByProducer().Values)
				{
					if (items.Contains(lastAdmittedLink))
					{
						inFlight = true;
						break;
					}
				}
			}

			if (RefineryFlushSites.CarryHolds(lastAdmittedLink, lastAdmittedLinkTarget, target, parked, released, inFlight))
				carriedLinkBuilding = lastAdmittedLink;
			else
			{
				lastAdmittedLink = null;
				lastAdmittedLinkTarget = -1;
			}
		}

		string IBotExpansionTargetProvider.CarriedLinkBuilding =>
			LawActive && Info.DriveBaseCrawl && RefineryFlushOn ? carriedLinkBuilding : null;
	}
}
