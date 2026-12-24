#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using CAAIUtils = OpenRA.Mods.CA.AIUtils;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-FIX-E X5 (crawl_refinery_follow; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_01/_02, review K3), DEV only and only while the decision log is enabled: after crawl_stop refinery_reachable
	// the field is followed until its refinery stands or the field leaves the plan, one slot per field, and the row names what holds the refinery back (RCA open check H-R).
	// Observation only: it reads state the planner, the queues and the harvester module already hold; no order, cash or random draw changes. A release build compiles none of it.
	public partial class ExpansionPlannerBotModule
	{
		readonly Dictionary<int, CrawlRefineryFollow.Slot> crawlRefineryFollow = new();
		readonly List<CrawlRefineryFollow.Slot> crawlRefineryFollowPass = new();

		// G_REF_2_PARK_ORPHAN_RCA_01 C2: per field, how many follows ended expired (DEV only, not saved; a placed refinery clears it).
		readonly Dictionary<int, int> crawlRefineryFollowRepeats = new();

		// The stop of RecordCrawlLinkStop: the field's slot starts (or restarts), at the centre this plan scored it with.
		void StartCrawlRefineryFollow(int field, int tick)
		{
			// Fable K1 (review 70e76841): the field is reached again before the follow update saw its wait park end. Close the open slot as expired first (its closing row
			// carries the last blocker it wrote), so the orphan loop shows an end row per round and a growing repeat count.
			var open = CrawlRefineryFollow.CloseForRestart(crawlRefineryFollow, crawlRefineryFollowRepeats, field);
			if (open != null && CrawlDecisionLogOn)
				decisionHub.Decisions.Commit(CrawlRefineryFollow.EndLine(Seat, tick, ModuleId, open, "", "expired", open.LastBlocker ?? "none", ""));

			CPos? center = null;
			foreach (var f in LastScores)
			{
				if (f.Index == field)
				{
					center = f.Center;
					break;
				}
			}

			if (!center.HasValue && initialCenters.TryGetValue(field, out var first))
				center = first;

			if (center.HasValue)
				CrawlRefineryFollow.Start(crawlRefineryFollow, field, center.Value, tick, crawlRefineryFollowRepeats.TryGetValue(field, out var repeat) ? repeat : 0);
		}

		// G_REF_2_PARK_ORPHAN_RCA_01 F2: does the claim hold the field? null = an anchor of the field is in the kept claim order and not blocked; else served / blocked / no_demand
		// (CrawlRefineryFollow.ClaimDetailOf). REFINERY-FIRST-01 (B4): the slot's index is the resource map's square; the claim numbers connected resource patches (ResourceFieldIdForAnchor), so the
		// slot's centre finds its zone and the zone its patch. Compared raw, a field with demand 1 read as no_demand (USER game g2, field 7). The served test is AnchorServedOrPending's
		// first clause. Reads the per-tick caches the claim probes share (DemandVerdict, FieldGateBlocks); the static world changes only at frame end, so a read here equals the
		// claim's own read this tick.
		string FollowClaimDetail(int field, int tick)
		{
			if (RefDemandZones && crawlRefineryFollow.TryGetValue(field, out var followed))
				field = ResourceFieldIdForAnchor(NearestZone(followed.Center));

			var inOrder = false;
			foreach (var i in keptClaimOrder)
			{
				if (i < anchors.Count && ResourceFieldIdForAnchor(i) == field && !AnchorBlockedForClaims(i, tick))
				{
					inOrder = true;
					break;
				}
			}

			var anyServed = false;
			var anyBlocked = false;
			if (!inOrder)
			{
				for (var a = 0; a < anchors.Count; a++)
				{
					if (ResourceFieldIdForAnchor(a) != field)
						continue;

					anyServed |= RefLearnArmed ? RefineryDemand.Covers(DemandVerdict(a)) : a < lastAssigned.Length && lastAssigned[a] >= 0;
					anyBlocked |= AnchorBlockedForClaims(a, tick);
				}
			}

			return CrawlRefineryFollow.ClaimDetailOf(inOrder, anyServed, anyBlocked);
		}

		// FIELD-ORDER S2b step A (Orchestrator 12-23, USER game g15: one refinery all game while the planner wanted one). A second row beside every follow row: what the refinery side says about the
		// followed field per anchor of its patch (same patch lookup as FollowClaimDetail), the zone facts behind the verdict, and the builder facts the first blocker hides. Reads only.
		BotDecisionLine FollowVerdictLine(CrawlRefineryFollow.Slot slot, int tick, bool queued, bool producing, bool noCash, bool valueCap, bool lanesFull, string busyItem, string earlierStage, long bank)
		{
			var nearest = RefDemandZones ? NearestZone(slot.Center) : -1;
			var patch = RefDemandZones ? ResourceFieldIdForAnchor(nearest) : slot.Field;
			var site = FlushNoSite();
			int count = 0, demand = 0, outOfRadius = 0, unreachable = 0, zoneCap = 0, allied = 0, inOrder = 0, noSite = 0;
			for (var a = 0; a < anchors.Count; a++)
			{
				if (ResourceFieldIdForAnchor(a) != patch)
					continue;

				count++;
				switch (DemandVerdict(a))
				{
					case RefineryDemand.Verdict.Demand: demand++; break;
					case RefineryDemand.Verdict.OutOfRadius: outOfRadius++; break;
					case RefineryDemand.Verdict.Unreachable: unreachable++; break;
					case RefineryDemand.Verdict.ZoneCap: zoneCap++; break;
					default: allied++; break;
				}

				if (keptClaimOrder.Contains(a))
					inOrder++;

				if (site != null && site(a))
					noSite++;
			}

			// The zone of the nearest anchor: the yard radius, the harvester route and the crawl-touch clause of RefreshZoneReach, as last computed.
			var z = nearest >= 0 && nearest < anchorFieldIds.Length ? anchorFieldIds[nearest] : -1;
			var known = z >= 0 && z < zoneInRadius.Length && z < zoneCellsById.Count;
			var touch = known && lastBuildingTiles != null && !zoneReachable[z] && FrontierTouchesRefineryZone(lastBuildingTiles, zoneCellsById[z], Info.ReachCells);
			return BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "crawl_follow_verdict")
				.Int("field", slot.Field)
				.Int("patch", patch)
				.Int("anchors", count)
				.Int("demand", demand)
				.Int("out_of_radius", outOfRadius)
				.Int("unreachable", unreachable)
				.Int("zone_cap", zoneCap)
				.Int("allied", allied)
				.Int("in_order", inOrder)
				.Int("no_site", noSite)
				.Int("zone", z)
				.Int("zone_in_radius", known && zoneInRadius[z] ? 1 : 0)
				.Int("zone_reachable", known && zoneReachable[z] ? 1 : 0)
				.Int("frontier_touch", touch ? 1 : 0)
				.Long("yard_dist_sq", known && z < zoneYardDistSq.Length ? zoneYardDistSq[z] : -1)
				.Int("yard_radius", Info.YardRadiusCells)
				.Int("standing", known ? ZoneStandingCount(z) : -1)
				.Int("cap", known ? ZoneCapAt(z) : -1)
				.Int("wanted", wantsRefinery ? 1 : 0)
				.Int("claimable", unclaimedAnchorsInReach)
				.Int("queued", queued ? 1 : 0)
				.Int("producing", producing ? 1 : 0)
				.Int("no_cash", noCash ? 1 : 0)
				.Long("bank", bank)
				.Int("value_cap", valueCap ? 1 : 0)
				.Int("lanes_full", lanesFull ? 1 : 0)
				.Str("busy_item", busyItem ?? "")
				.Str("earlier_stage", earlierStage ?? "");
		}

		// Every replan while a slot is set: one observation per followed field, a row when it is due (blocker change, end, or 1500 ticks).
		void UpdateCrawlRefineryFollow(List<FieldScore> scores, List<CPos> refineryCells, (ActorInfo Info, int Cost, int BuildTicks) refinery)
		{
			if (crawlRefineryFollow.Count == 0)
				return;

			if (!CrawlDecisionLogOn)
			{
				crawlRefineryFollow.Clear();
				return;
			}

			var tick = world.WorldTick;
			var reachSq = (long)Info.ReachCells * Info.ReachCells;

			// The building lanes, read once for all slots: a refinery in a queue (and whether it is the item being built), and the item holding the lanes when every lane is taken.
			var queued = false;
			var producing = false;
			string busyItem = null;
			var lanes = 0;
			var fullLanes = 0;
			foreach (var queue in BuildingQueueTypes().SelectMany(t => CAAIUtils.FindQueues(player, t)).Distinct())
			{
				lanes++;
				var first = true;
				foreach (var item in queue.AllQueued())
				{
					if (first)
					{
						fullLanes++;
						busyItem ??= item.Item;
					}

					if (world.Map.Rules.Actors.TryGetValue(item.Item, out var info) && info.HasTraitInfo<RefineryInfo>())
					{
						queued = true;
						producing |= first && item.Started;
					}

					first = false;
				}
			}

			var lanesFull = lanes > 0 && fullLanes == lanes;
			var bank = resources == null ? 0 : CashLedger.Bank(resources);
			var noCash = refinery.Info != null && bank < refinery.Cost && CurrentIncomePerTick() <= 0;
			var valueCap = false;
			foreach (var h in player.PlayerActor.TraitsImplementing<HarvesterBotModuleCA>())
				valueCap |= !h.IsTraitDisabled && h.CapHoldLatest;

			crawlRefineryFollowPass.Clear();
			crawlRefineryFollowPass.AddRange(crawlRefineryFollow.Values);
			foreach (var slot in crawlRefineryFollowPass)
			{
				var present = false;
				foreach (var f in scores)
				{
					if (f.Index == slot.Field)
					{
						present = true;
						break;
					}
				}

				var near = false;
				foreach (var c in refineryCells)
				{
					if ((c - slot.Center).LengthSquared <= reachSq)
					{
						near = true;
						break;
					}
				}

				// The stage that won the last building start after the stop, when it is earlier than the refinery-per-field stage.
				string earlierStage = null;
				foreach (var b in baseBuilders)
				{
					if (!b.IsTraitDisabled && b.LastBuildingPickTick >= slot.Since && b.LastBuildingPickStage != BaseBuildStage.None && b.LastBuildingPickStage < BaseBuildStage.S7RefineryPerField)
					{
						earlierStage = b.LastBuildingPickStage.ToString();
						break;
					}
				}

				var parked = parkedUntil.TryGetValue(slot.Field, out var until) && tick < until;
				// G_REF_2_PARK_ORPHAN_RCA_01 C2 + F2: the wait park's end closes the follow (expired), and the claim detail names a field the claim does not hold.
				var waitOver = !CrawlRefineryWaitParked(slot.Field);
				var observation = new CrawlRefineryFollow.Observation(present, parked, near, queued, producing, noCash, valueCap,
					lanesFull && !queued ? busyItem : null, earlierStage, wantsRefinery, waitOver, FollowClaimDetail(slot.Field, tick));
				if (!CrawlRefineryFollow.Advance(crawlRefineryFollow, slot, observation, tick, out var state, out var blocker))
					continue;

				var detail = CrawlRefineryFollow.DetailOf(observation, blocker);
				decisionHub.Decisions.Commit(CrawlRefineryFollow.Line(Seat, tick, ModuleId, slot, refinery.Info?.Name, state, blocker, detail));
				decisionHub.Decisions.Commit(FollowVerdictLine(slot, tick, queued, producing, noCash, valueCap, lanesFull, busyItem, earlierStage, bank));
				if (CrawlRefineryFollow.Ends(state))
				{
					decisionHub.Decisions.Commit(CrawlRefineryFollow.EndLine(Seat, tick, ModuleId, slot, refinery.Info?.Name, state, blocker, detail));
					CrawlRefineryFollow.NoteEnd(crawlRefineryFollowRepeats, slot.Field, state);
				}
			}
		}
	}
}
#endif
