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
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// REF-DEMAND-01 (Opus ruling + user final spec 2026-11-25, row ref_demand): the refinery law's demand. With the switch on the anchors are
	/// resource zones (RefineryDemand.Zones over every field's cells and spreader spots, built once), and a zone is in the law's in-reach set while it
	/// lies within YardRadiusCells of ANY own construction yard (each yard counts its own radius, expansion yards included), a harvester can reach it
	/// from such a yard (the hierarchical pathfinder's domain check, cached per (zone, yard) and refreshed when the yard set changes or every
	/// ReachRefreshTicks — no path search), no allied refinery serves it and fewer than RefineryPerZoneCap friendly refineries stand within
	/// RefinerySpacingCells of its anchor. Placement keeps RefinerySpacingCells from every friendly refinery (RefinerySpacingFallbackCells when a
	/// zone's search finds no site). Integer math only; friendly refineries in actor order; nothing iterates a hash container into a decision.
	/// </summary>
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateRefDemand;

		// The zone model (built once per field model): the anchor cell, field id (= zone index) and cell set of every zone.
		List<CPos> zoneAnchors;
		int[] zoneFieldIds = Array.Empty<int>();
		int[] zoneResourceFieldIds = Array.Empty<int>();
		List<IReadOnlyCollection<CPos>> zoneCellsById = new();
		bool zonesActive;

		// The yard cache: per (zone, yard) harvester connectivity; per zone the in-radius flag, the reachable flag and the squared yard distance.
		readonly Dictionary<(int Zone, CPos Yard), bool> zoneReach = new();
		List<CPos> zoneReachYards = new();
		List<CPos> zoneReachFrontier = new();
		int zoneReachTick = -1;
		bool[] zoneInRadius = Array.Empty<bool>();
		bool[] zoneReachable = Array.Empty<bool>();
		long[] zoneYardDistSq = Array.Empty<long>();

		// Friendly (own and allied) refinery cells, actor order, once per tick.
		readonly List<CPos> friendlyRefineryCells = new();
		readonly List<bool> friendlyRefineryOwn = new();
		int friendlyRefineryTick = -1;

		// The per-anchor verdicts and friendly counts, once per tick (and per anchor list).
		RefineryDemand.Verdict[] demandVerdicts = Array.Empty<RefineryDemand.Verdict>();
		int[] demandCounts = Array.Empty<int>();
		int demandVerdictTick = -1;
		List<CPos> demandVerdictAnchors;
		Func<int, RefineryDemand.Verdict> demandVerdictFunc;

		// The friendly count at an anchor when its pending commit was made: the commit has landed once the count rose.
		readonly Dictionary<CPos, int> zonePendingBase = new();

		bool RefDemandOn => Info.RefDemand && !IsTraitDisabled && Info.FieldCoverage && Info.DriveRefineries
			&& !ablateRefDemand.Off(player, AblationIds.RefDemand);

		bool RefDemandArmed => Info.RefDemand && zonesActive && LawActive;

		AblationLatch ablateRefLearn;
		bool RefLearnArmed => Info.RefLearn && RefDemandArmed && !ablateRefLearn.Off(player, AblationIds.RefLearn);
		IBotLearnedKnobs refineryKnobs;
		bool refineryKnobsResolved;
		IBotLearnedKnobs RefineryKnobs
		{
			get
			{
				if (!refineryKnobsResolved)
				{
					refineryKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
					refineryKnobsResolved = true;
				}

				return refineryKnobs;
			}
		}

		bool IBotExpansionTargetProvider.RefineryLearnActive => RefLearnArmed;
		// The learned BASE tier target (user D4: each knob starts at the baseline 2/4/6, not at the computed target). The caller keeps the personality percent and the clamp on top of it.
		int IBotExpansionTargetProvider.RefineryLearnTierBase(int tier)
		{
			tier = Math.Clamp(tier, 1, 3);
			var baseline = tier * 2;
			return RefineryLearn.Resolve(RefineryKnobs, $"refinery.target_t{tier}", baseline, baseline - 2, baseline + 2);
		}

		int refineryLearnTick = -1;
		int refineryLearnCap = 2;
		int refineryLearnSpacing = 10;
		void RefreshRefineryLearn()
		{
			var tick = world.WorldTick;
			if (refineryLearnTick >= 0 && tick - refineryLearnTick < RefTier.RecomputeTicks)
				return;

			refineryLearnTick = tick;
			refineryLearnCap = RefineryLearn.Resolve(RefineryKnobs, "refinery.zone_cap", 2, 1, 3);
			refineryLearnSpacing = RefineryLearn.Resolve(RefineryKnobs, "refinery.spacing", 10, 6, 14);
		}

		int LearnedZoneCap { get { RefreshRefineryLearn(); return refineryLearnCap; } }
		int LearnedSpacing { get { RefreshRefineryLearn(); return refineryLearnSpacing; } }
		int ActiveSpacing => RefLearnArmed ? LearnedSpacing : Info.RefinerySpacingCells;
		int ActiveFallbackSpacing => RefLearnArmed ? RefineryLearn.RelaxedSpacing(LearnedSpacing) : Info.RefinerySpacingFallbackCells;

		bool RefDemandZones => RefDemandArmed;

		// eco_timing_floor (HANS_PROFILE_DESIGN_01 row 1): while fewer own refineries stand than the time floor wants, every zone's cap is one higher. One value per tick.
		AblationLatch ablateEcoFloor;
		bool EcoFloorOn => Info.EcoTimingFloor && RefDemandArmed && !ablateEcoFloor.Off(player, AblationIds.EcoTimingFloor);
		int ecoLiftTick = -1;
		int ecoLift;

		/// <summary>A floor tick of this owner: the Hard value moved by EcoFloorStepTicks per rank (easier later, harder earlier); an unranked owner gets the Hard value.</summary>
		int EcoTick(int hard) => BotDifficultyLadder.Scale(hard + EcoFloorRules.HardRank * Info.EcoFloorStepTicks,
			hard - (BotDifficultyLadder.Difficulties.Length - 1 - EcoFloorRules.HardRank) * Info.EcoFloorStepTicks, player, hard);

		// ref2_floor (REF2-FIRST-01, USER BINDING 11-26): while fewer than two own refineries stand or are in production, every zone's cap is one higher, from tick 0, so a reachable field with room is claimable for ref2
		// even where the law says adequate. The switch lives on the base builder (IBotRef2First); this planner only reads it. One value per tick, 0 when off.
		IBotRef2First ref2First;
		bool ref2FirstResolved;
		int ref2LiftTick = -1;
		int ref2Lift;

		int Ref2FirstLift()
		{
			if (!RefDemandArmed)
				return 0;

			var tick = world.WorldTick;
			if (ref2LiftTick == tick)
				return ref2Lift;

			ref2LiftTick = tick;
			if (!ref2FirstResolved)
			{
				ref2First = player.PlayerActor.TraitsImplementing<IBotRef2First>().FirstOrDefault();
				ref2FirstResolved = true;
			}

			ref2Lift = 0;
			if (ref2First != null && ref2First.Ref2FloorArmed)
			{
				OwnRefineriesStandingAndQueued(out var own, out var queued);
				ref2Lift = Ref2First.LiftsCap(true, own, queued) ? 1 : 0;
			}

			return ref2Lift;
		}

		// Own standing refineries plus those in production (the same BuildingsBeingProduced sum UpdateAnchorClaim subtracts from the claimable anchors): with the next one queued a floor's lift drops at once,
		// or a still-empty second zone would be claimed for one more before it lands (Code Monkey FIX on REF2-FIRST-01; REF-TIER-01 reads the same pair).
		void OwnRefineriesStandingAndQueued(out int own, out int queued)
		{
			own = 0;
			FriendlyRefineryCells();
			for (var r = 0; r < friendlyRefineryOwn.Count; r++)
				if (friendlyRefineryOwn[r])
					own++;

			queued = 0;
			var builder = baseBuilders.FirstOrDefault(t => t.IsTraitEnabled());
			if (builder?.BuildingsBeingProduced != null)
				foreach (var r in builder.Info.RefineryTypes)
					if (builder.BuildingsBeingProduced.TryGetValue(r, out var inProduction))
						queued += inProduction;
		}

		// ref_tier_floor (REF-TIER-01, USER BINDING 11-26): while fewer own refineries stand or are in production than the tier target (2 early, +2 after a radar provider, +2 after a tech centre, scaled by
		// personality; the base builder owns the target and the switch, IBotRefTier), every zone's cap is one higher: a floor for refinery demand, never a hold. The lift only makes a field claimable
		// that the claim gate already accepts (reachable, room under the cap, an anchor), so a map with fewer fields simply stays below the target. One value per tick, 0 when off.
		IBotRefTier refTier;
		bool refTierResolved;
		int refTierLiftTick = -1;
		int refTierLift;

		int RefTierLift()
		{
			if (!RefDemandArmed)
				return 0;

			var tick = world.WorldTick;
			if (refTierLiftTick == tick)
				return refTierLift;

			refTierLiftTick = tick;
			if (!refTierResolved)
			{
				refTier = player.PlayerActor.TraitsImplementing<IBotRefTier>().FirstOrDefault();
				refTierResolved = true;
			}

			refTierLift = 0;
			if (refTier != null && refTier.RefTierArmed)
			{
				OwnRefineriesStandingAndQueued(out var own, out var queued);
				refTierLift = RefTier.LiftsCap(true, own, queued, refTier.RefTierTarget) ? 1 : 0;
			}

			return refTierLift;
		}

		int EcoFloorLift() => Math.Max(Math.Max(EcoTimeFloorLift(), Ref2FirstLift()), RefTierLift());

		int EcoTimeFloorLift()
		{
			if (!EcoFloorOn)
				return 0;

			var tick = world.WorldTick;
			if (ecoLiftTick == tick)
				return ecoLift;

			ecoLiftTick = tick;
			var own = 0;
			FriendlyRefineryCells();
			for (var r = 0; r < friendlyRefineryOwn.Count; r++)
				if (friendlyRefineryOwn[r])
					own++;

			var target = EcoFloorRules.RefineryTarget(tick, EcoTick(Info.EcoFloorRefinery2Tick), EcoTick(Info.EcoFloorRefinery3Tick), Info.EcoFloorLeadTicks, Math.Max(3, Info.EcoFloorLateRefineryTarget));
			ecoLift = EcoFloorRules.Lifts(true, own, target) ? 1 : 0;
			return ecoLift;
		}

		/// <summary>The demand verdict per anchor for ClaimOrder; null = the old ReachCells and served rule.</summary>
		Func<int, RefineryDemand.Verdict> DemandOverride => RefDemandArmed ? (demandVerdictFunc ??= DemandVerdict) : null;

		/// <summary>A claim's field centre: the zone anchor with the switch on, else the field model's centre as before.</summary>
		CPos ClaimFieldCenter(int fieldId, CPos anchor) => zonesActive ? anchor : fieldId < fields.Count ? fields[fieldId].Center : anchor;

		bool IBotExpansionTargetProvider.RefinerySpacingActive => RefDemandArmed && ActiveSpacing > 0;

		int IBotExpansionTargetProvider.RefinerySiteSpacingTier(CPos topLeft) => RefDemandArmed ? SpacingTierAt(topLeft) : RefineryDemand.SpacingAllowed;

		int SpacingTierAt(CPos topLeft)
		{
			// The same cap the classification and the field gate use (small-zone rule and ECO-TIMING-FLOOR lift included), or a site would be offered that the spacing then refuses.
			if (RefLearnArmed && NearestZone(topLeft) is var z && z >= 0 && ZoneStandingCount(z) >= ZoneCapAt(z) + EcoFloorLift())
				return RefineryDemand.SpacingRefused;

			return RefineryDemand.SpacingTier(topLeft, FriendlyRefineryCells(), ActiveSpacing, ActiveFallbackSpacing);
		}

		// Assign each friendly refinery to the nearest resource-zone anchor, with deterministic index ties.
		// Cache the counts per tick so a paged placement search never scans all refineries per candidate.
		int zoneStandingTick = -1;
		int[] zoneStanding = Array.Empty<int>();
		int NearestZone(CPos cell)
		{
			if (zoneAnchors == null || zoneAnchors.Count == 0)
				return -1;

			return RefineryLearn.NearestZone(cell, zoneAnchors);
		}

		int ZoneStandingCount(int zone)
		{
			// No zone model yet (before BuildZones) = nothing stands in any zone.
			if (zoneAnchors == null || zoneAnchors.Count == 0)
				return 0;

			var tick = world.WorldTick;
			if (zoneStandingTick != tick || zoneStanding.Length != zoneAnchors.Count)
			{
				zoneStandingTick = tick;
				zoneStanding = new int[zoneAnchors.Count];
				foreach (var cell in FriendlyRefineryCells())
				{
					var z = NearestZone(cell);
					if (z >= 0)
						zoneStanding[z]++;
				}
			}

			return zone >= 0 && zone < zoneStanding.Length ? zoneStanding[zone] : 0;
		}

		/// <summary>
		/// Builds the zones once: every field's cells plus the spreaders that belong to it (the FE-1 field assignment), then the spreaders of no
		/// field. Field id order, then zone order. True when at least one zone exists.
		/// </summary>
		bool EnsureZoneModel(IReadOnlyList<CPos> spreaders)
		{
			if (zoneAnchors != null)
				return zoneAnchors.Count > 0;

			var distinct = spreaders.Distinct().ToList();
			var fieldCells = fields.Select(f => (IReadOnlyCollection<CPos>)f.Cells).ToList();
			var spreaderFields = AssignAnchorFields(distinct, distinct.Count, fieldCells, fields.Select(f => f.Center).ToList(), Info.SpreaderFieldRadiusCells);
			var zones = new List<List<CPos>>();
			var resourceFieldIdsForZones = new List<int>();
			var points = 0;
			for (var f = 0; f < fields.Count; f++)
			{
				var set = new List<CPos>(fields[f].Cells);
				for (var s = 0; s < distinct.Count; s++)
					if (spreaderFields[s] == f)
						set.Add(distinct[s]);

				points += set.Count;
				var fieldZones = RefineryDemand.Zones(set, Info.RefineryZoneRadius);
				zones.AddRange(fieldZones);
				resourceFieldIdsForZones.AddRange(Enumerable.Repeat(f, fieldZones.Count));
			}

			var orphans = new List<CPos>();
			for (var s = 0; s < distinct.Count; s++)
				if (spreaderFields[s] >= fields.Count)
					orphans.Add(distinct[s]);

			points += orphans.Count;
			var orphanZones = RefineryDemand.Zones(orphans, Info.RefineryZoneRadius);
			zones.AddRange(orphanZones);
			resourceFieldIdsForZones.AddRange(Enumerable.Repeat(-1, orphanZones.Count));

			zoneAnchors = new List<CPos>(zones.Count);
			zoneFieldIds = new int[zones.Count];
			zoneResourceFieldIds = resourceFieldIdsForZones.ToArray();
			zoneCellsById = new List<IReadOnlyCollection<CPos>>(zones.Count);
			for (var z = 0; z < zones.Count; z++)
			{
				zoneAnchors.Add(RefineryDemand.ZoneAnchor(zones[z]));
				zoneFieldIds[z] = z;
				zoneCellsById.Add(zones[z]);
			}

			// Built in the loading screen (PERF-EXP-ENG-01 item 4): the observer row is written when the model is first used, with the counts kept here.
			if (loadModelBuilding)
			{
				loadZoneCount = zones.Count;
				loadZonePoints = points;
			}
			else
				ZonesBuiltObserved(zones.Count, fields.Count, points);

			return zoneAnchors.Count > 0;
		}

		int ResourceFieldIdForAnchor(int anchorIndex)
		{
			if (anchorIndex < 0 || anchorIndex >= anchorFieldIds.Length)
				return -1;

			var fieldId = anchorFieldIds[anchorIndex];
			return RefDemandZones
				? fieldId >= 0 && fieldId < zoneResourceFieldIds.Length ? zoneResourceFieldIds[fieldId] : -1
				: fieldId;
		}

		int ResourceFieldIdForClaim(RefineryAnchorClaim claim)
		{
			if (!RefDemandZones)
				return claim.FieldId;

			return claim.FieldId >= 0 && claim.FieldId < zoneResourceFieldIds.Length
				? zoneResourceFieldIds[claim.FieldId] : -1;
		}

		bool ResourceFieldServedOrPending(int resourceFieldId)
		{
			for (var i = 0; i < anchors.Count && i < anchorFieldIds.Length; i++)
			{
				if (ResourceFieldIdForAnchor(i) != resourceFieldId)
					continue;

				var pending = anchorPendingUntil.TryGetValue(anchors[i], out var until) && world.WorldTick < until;
				var served = RefLearnArmed ? RefineryDemand.Covers(DemandVerdict(i)) : i < lastAssigned.Length && lastAssigned[i] >= 0;
				if (pending || served)
					return true;
			}

			return false;
		}

		bool ResourceFieldPending(int resourceFieldId)
		{
			for (var i = 0; i < anchors.Count && i < anchorFieldIds.Length; i++)
				if (ResourceFieldIdForAnchor(i) == resourceFieldId
					&& anchorPendingUntil.TryGetValue(anchors[i], out var until) && world.WorldTick < until)
					return true;

			return false;
		}

		/// <summary>Own and allied refinery cells, rebuilt at most once per tick in actor order (fog: allies share their vision).</summary>
		List<CPos> FriendlyRefineryCells()
		{
			var tick = world.WorldTick;
			if (friendlyRefineryTick == tick)
				return friendlyRefineryCells;

			friendlyRefineryTick = tick;
			friendlyRefineryCells.Clear();
			friendlyRefineryOwn.Clear();
			CollectFriendlyRefineries(friendlyRefineryCells, friendlyRefineryOwn);
			return friendlyRefineryCells;
		}

		// Fog honesty: only own and allied refineries (allies share their vision); the site is manifested in tools/audit/fog_honesty_manifest.json.
		void CollectFriendlyRefineries(List<CPos> cells, List<bool> own)
		{
			foreach (var a in world.ActorsHavingTrait<Refinery>())
			{
				if (a.IsDead || !a.IsInWorld || a.Owner == null)
					continue;

				var isOwn = a.Owner == player;
				if (!isOwn && !BotTeam.SameTeam(player, a.Owner))
					continue;

				// MAIN-BUILDING-REFINERY-01: a main building serves no field, neither our own nor an ally's.
				if (!CountsAsFieldRefinery(a.Info))
					continue;

				cells.Add(a.Location);
				own?.Add(isOwn);
			}
		}

		/// <summary>The refinery cap of zone <paramref name="z"/>: 1 for a small zone (RefinerySecondPerZoneMinCells), else RefineryPerZoneCap.</summary>
		int ZoneCapAt(int z) =>
			RefineryDemand.ZoneCapFor(RefLearnArmed ? LearnedZoneCap : Info.RefineryPerZoneCap, z >= 0 && z < zoneCellsById.Count ? zoneCellsById[z].Count : 0, Info.RefinerySecondPerZoneMinCells); // the small-zone cap of 1 survives arming (safety rule)

		RefineryDemand.Verdict DemandVerdict(int a)
		{
			var tick = world.WorldTick;
			if (demandVerdictTick != tick || !ReferenceEquals(demandVerdictAnchors, anchors) || demandVerdicts.Length != anchors.Count)
				RefreshDemandVerdicts(tick);

			return a < demandVerdicts.Length ? demandVerdicts[a] : RefineryDemand.Verdict.OutOfRadius;
		}

		void RefreshDemandVerdicts(int tick)
		{
			demandVerdictTick = tick;
			demandVerdictAnchors = anchors;
			RefreshZoneReach(tick);
			var friendly = FriendlyRefineryCells();
			var serve = Info.AnchorServeRadiusCells > 0 ? Info.AnchorServeRadiusCells : Info.ClaimRadiusCells;
			if (demandVerdicts.Length != anchors.Count)
			{
				demandVerdicts = new RefineryDemand.Verdict[anchors.Count];
				demandCounts = new int[anchors.Count];
			}

			for (var a = 0; a < anchors.Count; a++)
			{
				var allied = false;
				var count = 0;
				for (var r = 0; r < friendly.Count; r++)
				{
					var d2 = RefineryDemand.DistanceSq(friendly[r], anchors[a]);
					if (!friendlyRefineryOwn[r] && RefineryDemand.Within(d2, serve))
						allied = true;

					if (RefineryDemand.Covered(d2, ActiveSpacing))
						count++;
				}

				var z = a < anchorFieldIds.Length ? anchorFieldIds[a] : -1;
				if (RefLearnArmed)
				{
					count = ZoneStandingCount(z);
					allied = false;
				}
				var inRadius = z >= 0 && z < zoneInRadius.Length && zoneInRadius[z];
				var reachable = z >= 0 && z < zoneReachable.Length && zoneReachable[z];
				demandCounts[a] = count;
				demandVerdicts[a] = RefineryDemand.Classify(inRadius, reachable, allied, count, ZoneCapAt(z) + EcoFloorLift());
			}
		}

		/// <summary>
		/// The yard cache: due when the own yard set changed (a yard deployed, died or moved) or ReachRefreshTicks passed. An interval refresh
		/// forgets every (zone, yard) connectivity verdict; a yard change keeps the verdicts of the yards that stay. Each yard counts its own radius.
		/// </summary>
		void RefreshZoneReach(int tick)
		{
			var yards = ownYardCells;
			var frontier = Info.RefDemandCrawlReach ? lastBuildingTiles : null;
			var changed = (frontier != null && !frontier.SequenceEqual(zoneReachFrontier))
				|| !yards.SequenceEqual(zoneReachYards) || zoneInRadius.Length != zoneCellsById.Count;
			if (!RefineryDemand.ReachRefreshDue(tick, zoneReachTick, Info.ReachRefreshTicks, changed))
				return;

			var interval = zoneReachTick < 0 || tick - zoneReachTick >= Math.Max(1, Info.ReachRefreshTicks);
			if (interval)
			{
				zoneReach.Clear();
				zoneReachTick = tick;
			}
			else
			{
				// Drop the verdicts of yards that are gone; the kept ones stay valid until the interval refresh.
				foreach (var key in zoneReach.Keys.Where(k => !yards.Contains(k.Yard)).ToList())
					zoneReach.Remove(key);
			}

			zoneReachYards = new List<CPos>(yards);
			zoneReachFrontier.Clear();
			if (frontier != null)
				zoneReachFrontier.AddRange(frontier);
			var n = zoneCellsById.Count;
			zoneInRadius = new bool[n];
			zoneReachable = new bool[n];
			zoneYardDistSq = new long[n];
			for (var z = 0; z < n; z++)
			{
				var cells = zoneCellsById[z];
				var best = long.MaxValue;
				foreach (var yard in yards)
				{
					var d = long.MaxValue;
					foreach (var c in cells)
						d = Math.Min(d, RefineryDemand.DistanceSq(c, yard));

					best = Math.Min(best, d);
					if (!RefineryDemand.Within(d, Info.YardRadiusCells))
						continue;

					zoneInRadius[z] = true;
					if (zoneReachable[z])
						continue;

					if (!zoneReach.TryGetValue((z, yard), out var reach))
						zoneReach[(z, yard)] = reach = YardReachesZone(yard, cells);

					zoneReachable[z] = reach;
				}

				// A crawl grows build reach without moving the yard. Keep the existing yard-to-zone
				// harvester route requirement, and let the normal refinery claim and placement gates decide legality.
				if (!zoneReachable[z] && yards.Count > 0 && frontier != null
					&& FrontierTouchesRefineryZone(frontier, cells, Info.ReachCells))
				{
					zoneInRadius[z] = true;
					foreach (var yard in yards)
					{
						if (!zoneReach.TryGetValue((z, yard), out var reach))
							zoneReach[(z, yard)] = reach = YardReachesZone(yard, cells);

						if (!reach)
							continue;

						zoneReachable[z] = true;
						break;
					}
				}

				zoneYardDistSq[z] = best;
			}
		}

		// PERF-LOOP-JIT-01: compiled fully by the load warm-up, so its loops are not compiled again during play.
		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
		internal static bool FrontierTouchesRefineryZone(IReadOnlyList<CPos> frontier, IReadOnlyCollection<CPos> zone, int reach)
		{
			foreach (var cell in zone)
				foreach (var tile in frontier)
					if (RefineryDemand.Within(RefineryDemand.DistanceSq(cell, tile), reach))
						return true;

			return false;
		}

		/// <summary>
		/// The cheap connectivity query only (the abstract-domain lookup the MCV site check uses), for every harvester locomotor: the zone is reachable
		/// when ANY of its cells is in the same domain as the yard (the yard cell, else the ring three cells around it for a boxed-in top-left; a
		/// cell's neighbours count for a spreader point). No path search. No path finder or no harvester profile = NOT reachable.
		/// </summary>
		bool YardReachesZone(CPos yard, IReadOnlyCollection<CPos> cells)
		{
			var specs = HarvesterSpecs();
			if (pathFinder == null || specs.Length == 0)
				return false;

			foreach (var spec in specs)
			{
				var locomotor = spec.Locomotor;
				if (RefineryDemand.AnyCellReachable(cells, true, c => DomainReaches(locomotor, yard, c, true)))
					return true;

				for (var dy = -3; dy <= 3; dy++)
					for (var dx = -3; dx <= 3; dx++)
					{
						if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != 3)
							continue;

						var source = new CPos(yard.X + dx, yard.Y + dy);
						if (world.Map.Contains(source) && RefineryDemand.AnyCellReachable(cells, true, c => DomainReaches(locomotor, source, c, false)))
							return true;
					}
			}

			return false;
		}

		// One domain-index query from <paramref name="from"/> to the cell (and, when asked, to a cell next to it).
		bool DomainReaches(Locomotor locomotor, CPos from, CPos cell, bool neighbours)
		{
			if (pathFinder.PathMightExistForLocomotorBlockedByImmovable(locomotor, from, cell))
				return true;

			if (!neighbours)
				return false;

			for (var dy = -1; dy <= 1; dy++)
				for (var dx = -1; dx <= 1; dx++)
				{
					var next = new CPos(cell.X + dx, cell.Y + dy);
					if ((dx != 0 || dy != 0) && world.Map.Contains(next) && pathFinder.PathMightExistForLocomotorBlockedByImmovable(locomotor, from, next))
						return true;
				}

			return false;
		}

		/// <summary>The pending commit at this anchor counts the friendly refineries standing at it now.</summary>
		void ZonePendingRecord(CPos anchor)
		{
			if (!RefDemandArmed)
				return;

			zonePendingBase[anchor] = RefLearnArmed ? ZoneStandingCount(NearestZone(anchor)) : RefineryDemand.CountWithin(anchor, FriendlyRefineryCells(), ActiveSpacing);
		}

		/// <summary>The committed refinery landed: more friendly refineries stand at the zone than at the commit (no record = the route-served test).</summary>
		bool ZonePendingLanded(int index, CPos anchor)
		{
			if (!zonePendingBase.TryGetValue(anchor, out var before))
				return lastAssigned[index] >= 0;

			return (RefLearnArmed ? ZoneStandingCount(NearestZone(anchor)) : RefineryDemand.CountWithin(anchor, FriendlyRefineryCells(), ActiveSpacing)) > before;
		}

		/// <summary>ref_anchor_from_demand: the situation row's zone counters (record-only; counted per zone id).</summary>
		public readonly struct ZoneLogCounts
		{
			public readonly int Zones, InReach, Served, InReachUnserved, AnchorsInReachUnserved, CoverageMilli;
			public readonly int[] InReachUnservedIds;

			public ZoneLogCounts(int zones, int inReach, int served, int inReachUnserved, int anchorsInReachUnserved, int coverageMilli, int[] inReachUnservedIds)
			{
				Zones = zones;
				InReach = inReach;
				Served = served;
				InReachUnserved = inReachUnserved;
				AnchorsInReachUnserved = anchorsInReachUnserved;
				CoverageMilli = coverageMilli;
				InReachUnservedIds = inReachUnservedIds;
			}
		}

		/// <summary>
		/// ref_anchor_from_demand: the REF-DEMAND verdicts as the situation row's counters. Per zone: in reach = in the yard radius and reachable (any verdict); served = an ally's refinery serves it
		/// or it is at its cap (AlliedServed, ZoneCap); unserved in reach = the Demand verdict (what the law claims); covered = in reach or served. Anchors in reach unserved counts anchors, not zones.
		/// Pure, for the tests. The first anchor of a zone speaks for the zone.
		/// </summary>
		public static ZoneLogCounts CountZones(IReadOnlyList<RefineryDemand.Verdict> verdicts, IReadOnlyList<int> zoneIds, IReadOnlyList<bool> inRadius, IReadOnlyList<bool> reachable)
		{
			var seen = new HashSet<int>();
			var unserved = new List<int>();
			int zones = 0, inReach = 0, served = 0, covered = 0, anchorsUnserved = 0;
			for (var a = 0; a < verdicts.Count; a++)
			{
				var v = verdicts[a];
				if (v == RefineryDemand.Verdict.Demand)
					anchorsUnserved++;

				var z = a < zoneIds.Count ? zoneIds[a] : -1;
				if (z < 0 || !seen.Add(z))
					continue;

				zones++;
				var reach = z < inRadius.Count && inRadius[z] && z < reachable.Count && reachable[z];
				var isServed = v == RefineryDemand.Verdict.AlliedServed || v == RefineryDemand.Verdict.ZoneCap;
				if (reach)
					inReach++;
				if (isServed)
					served++;
				if (reach || isServed)
					covered++;
				if (v == RefineryDemand.Verdict.Demand)
					unserved.Add(z);
			}

			unserved.Sort();
			return new ZoneLogCounts(zones, inReach, served, unserved.Count, anchorsUnserved, zones == 0 ? 0 : covered * 1000 / zones, unserved.ToArray());
		}

		/// <summary>ref_anchor_from_demand: the counters of the last verdicts, or null when REF-DEMAND is not armed or has no verdicts yet. Reads state only (no refresh), so DEV and release decide alike.</summary>
		public ZoneLogCounts? ZoneCountsForLog() =>
			RefDemandArmed && anchors.Count > 0 && demandVerdicts.Length == anchors.Count
				? CountZones(demandVerdicts, anchorFieldIds, zoneInRadius, zoneReachable)
				: null;

		// ---- DEV only: every call below is compiled out of a release build, arguments included. ----
		IBotRefineryDemandObserver[] demandObservers;

		IBotRefineryDemandObserver[] DemandObservers => demandObservers ??= world.WorldActor.TraitsImplementing<IBotRefineryDemandObserver>().ToArray();

		int ZoneOf(CPos anchor)
		{
			var i = anchors.IndexOf(anchor);
			return i >= 0 && i < anchorFieldIds.Length ? anchorFieldIds[i] : -1;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ZonesBuiltObserved(int zones, int fieldCount, int points)
		{
			foreach (var o in DemandObservers)
				o.RefineryZonesBuilt(player, world.WorldTick, zones, fieldCount, points, Info.RefineryZoneRadius);
		}

		// Reads only what the anchor update just computed this tick (no refresh of its own), so DEV and release take the same decisions.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefDemandObserved(int tick)
		{
			if (!RefDemandArmed || DemandObservers.Length == 0 || demandVerdictTick != tick || demandVerdicts.Length != anchors.Count)
				return;

			// The demand is the eligible zone count, the very counter gameplay uses (ClaimOrder's unserved-in-reach); the cap left is its own field.
			var inDemand = 0;
			var demand = RefineryDemand.EligibleZones(anchors.Count, i => demandVerdicts[i], CoverageUnknown);
			var capLeft = 0;
			var outOfRadius = 0;
			var unreachable = 0;
			var capped = 0;
			var allied = 0;
			for (var a = 0; a < anchors.Count; a++)
			{
				var v = demandVerdicts[a];
				var z = a < anchorFieldIds.Length ? anchorFieldIds[a] : -1;
				var cap = ZoneCapAt(z);
				var reason = RefineryDemand.Reason(v);
				var want = RefineryDemand.Eligible(v, CoverageUnknown(a)) ? 1 : 0;
				var left = RefineryDemand.CapRemaining(v, cap, demandCounts[a]);
				switch (v)
				{
					case RefineryDemand.Verdict.Demand:
						inDemand++;
						capLeft += left;
						if (FieldGateBlocks(a, tick))
							reason = "zone_gate";
						break;
					case RefineryDemand.Verdict.OutOfRadius: outOfRadius++; break;
					case RefineryDemand.Verdict.Unreachable: unreachable++; break;
					case RefineryDemand.Verdict.ZoneCap: capped++; break;
					default: allied++; break;
				}

				var d2 = z >= 0 && z < zoneYardDistSq.Length ? zoneYardDistSq[z] : long.MaxValue;
				var yardDistance = d2 == long.MaxValue ? -1 : Exts.ISqrt((int)Math.Min(int.MaxValue, d2));
				foreach (var o in DemandObservers)
					o.RefineryZoneVerdict(player, tick, z, anchors[a], Info.RefineryZoneRadius, reason, demandCounts[a], want, left, yardDistance);
			}

			var own = 0;
			for (var r = 0; r < friendlyRefineryOwn.Count; r++)
				if (friendlyRefineryOwn[r])
					own++;

			foreach (var o in DemandObservers)
				o.RefineryDemandSummary(player, tick, anchors.Count, inDemand, demand, capLeft, own, friendlyRefineryCells.Count, outOfRadius, unreachable, capped, allied);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void AnchorParkedObserved(CPos anchor, string reason, int untilTick)
		{
			foreach (var o in DemandObservers)
				o.RefineryAnchorParked(player, world.WorldTick, ZoneOf(anchor), anchor, reason, untilTick);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void AnchorPendingObserved(CPos anchor, int untilTick)
		{
			foreach (var o in DemandObservers)
				o.RefineryAnchorPending(player, world.WorldTick, ZoneOf(anchor), anchor, untilTick);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RefineryPlacedObserved(CPos? anchor, CPos site)
		{
			if (DemandObservers.Length == 0)
				return;

			// Its own friendly list: the per-tick cache stays exactly where the release build fills it.
			var friendly = new List<CPos>();
			CollectFriendlyRefineries(friendly, null);

			var nearest = RefineryDemand.NearestSq(site, friendly);
			var cells = nearest == long.MaxValue ? -1 : Exts.ISqrt((int)Math.Min(int.MaxValue, nearest));
			var fallback = RefDemandArmed
				&& RefineryDemand.SpacingTier(site, friendly, ActiveSpacing, ActiveFallbackSpacing) == RefineryDemand.SpacingFallbackOnly;
			foreach (var o in DemandObservers)
				o.RefineryPlaced(player, world.WorldTick, anchor.HasValue ? ZoneOf(anchor.Value) : -1, anchor ?? site, site, fallback, cells);
		}
	}
}
