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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// One published load per physical crawl step, shared by every queue. A repeated
	// planner visit is not a new step. Speculative A5 probes never spend this receipt.
	public sealed class CrawlPowerWait
	{
		readonly int field;
		readonly CPos? edge;
		readonly CPos? frontier;
		int placedAtOrder;
		public readonly ActorInfo Load;
		public bool Ordered { get; private set; }

		CrawlPowerWait(ActorInfo load, int field, CPos? edge, CPos? frontier)
		{
			Load = load;
			this.field = field;
			this.edge = edge;
			this.frontier = frontier;
		}

		public static CrawlPowerWait Publish(CrawlPowerWait previous, ActorInfo blocked, string admitted,
			int field, CPos? edge, CPos? frontier)
		{
			if (blocked == null || blocked.Name != admitted || field < 0)
				return null;

			if (previous != null && previous.Load == blocked && previous.field == field &&
				previous.edge == edge && previous.frontier == frontier)
				return previous;

			return new CrawlPowerWait(blocked, field, edge, frontier);
		}

		// Called only after the floor confirms this load is still blocked.
		public bool SpentForBlockedLoad(ActorInfo load, int placedSupply)
		{
			if (!Ordered || Load != load)
				return false;

			if (placedSupply > placedAtOrder)
				Ordered = false;

			return Ordered;
		}

		public void NotePlantOrdered(ActorInfo load, int placedSupply)
		{
			if (Load != load || Ordered)
				return;

			placedAtOrder = placedSupply;
			Ordered = true;
		}
	}

	/// <summary>
	/// ECON-A-FIX (REVIEW_2026-10-06_econ_a R6, REF-1 §12.24 v2): anchor reservations owned by expansion
	/// demands — while a demand's refinery sits on a producer queue its anchor is off the market for
	/// every other claim, so a second producer cannot take it before the bound item lands. World-free
	/// (the tick and the "anchor already taken" probe are supplied by the caller) so the lifecycle —
	/// reserve, refresh, release, expire, commit — is directly testable.
	/// </summary>
	public sealed class RefineryAnchorReservations
	{
		readonly Dictionary<CPos, (int Until, object Owner)> held = new();

		public int Count => held.Count;

		/// <summary>Held (unexpired) by exactly this owner.</summary>
		public bool LiveFor(CPos anchor, object owner, int now) =>
			held.TryGetValue(anchor, out var r) && now < r.Until && ReferenceEquals(r.Owner, owner);

		/// <summary>Held (unexpired) by anyone — the anchor is off the market for other claims.</summary>
		public bool LiveAt(CPos anchor, int now) =>
			held.TryGetValue(anchor, out var r) && now < r.Until;

		/// <summary>
		/// Take or refresh <paramref name="owner"/>'s hold until <paramref name="until"/>. Refused while a
		/// different owner holds it live, or while the anchor is otherwise taken (served, parked,
		/// pending — the caller's probe). An expired hold lapses and can be re-taken by anyone.
		/// </summary>
		public bool TryReserve(CPos anchor, object owner, int now, int until, Func<CPos, bool> taken)
		{
			if (held.TryGetValue(anchor, out var r) && now < r.Until)
			{
				if (!ReferenceEquals(r.Owner, owner))
					return false;

				held[anchor] = (until, owner);
				return true;
			}

			if (taken != null && taken(anchor))
				return false;

			held[anchor] = (until, owner);
			return true;
		}

		/// <summary>The owner lets go early (expiry, unbind, adoption failure). No-op for anyone else.</summary>
		public bool Release(CPos anchor, object owner)
		{
			if (!held.TryGetValue(anchor, out var r) || !ReferenceEquals(r.Owner, owner))
				return false;

			held.Remove(anchor);
			return true;
		}

		/// <summary>Ground truth overrides: a committed anchor's reservation is done whoever owned it.</summary>
		public void Clear(CPos anchor) => held.Remove(anchor);

		/// <summary>Drop every anchor of a set a commit consumed — idempotent, whoever owned each member.</summary>
		public void ClearAll(IReadOnlyCollection<CPos> anchors)
		{
			foreach (var anchor in anchors)
				held.Remove(anchor);
		}

		/// <summary>
		/// REPAIR-B3 (SPEC_2026-10-09 shared coverage): the atomic multi-anchor transaction — one call
		/// validates the whole set against live reservations (foreign owner refuses) and the caller's
		/// taken probe, then commits all members or none. Never reserves the first anchor and fails on
		/// the second; members the same owner already holds live are refreshed together.
		/// </summary>
		public bool TryReserveAll(IReadOnlyCollection<CPos> anchors, object owner, int now, int until, Func<CPos, bool> taken)
		{
			foreach (var anchor in anchors)
			{
				if (held.TryGetValue(anchor, out var r) && now < r.Until)
				{
					if (!ReferenceEquals(r.Owner, owner))
						return false;
				}
				else if (taken != null && taken(anchor))
					return false;
			}

			foreach (var anchor in anchors)
				held[anchor] = (until, owner);

			return true;
		}

		/// <summary>Release every member the owner holds live — idempotent; returns the count released.</summary>
		public int ReleaseAll(IReadOnlyCollection<CPos> anchors, object owner)
		{
			var released = 0;
			foreach (var anchor in anchors)
				if (Release(anchor, owner))
					released++;

			return released;
		}

		/// <summary>
		/// REPAIR-B3: release every anchor <paramref name="owner"/> holds — the set-free teardown:
		/// the set reserved at admission may have drifted by release time (members taken, covered,
		/// or re-modelled elsewhere), so releasing by owner cannot leak a member a recomputed set
		/// forgot. Idempotent; returns the count released.
		/// </summary>
		public int ReleaseAllForOwner(object owner)
		{
			var released = 0;
			foreach (var kv in held.ToList())
				if (ReferenceEquals(kv.Value.Owner, owner))
				{
					held.Remove(kv.Key);
					released++;
				}

			return released;
		}

		/// <summary>Every member live-held by exactly this owner.</summary>
		public bool LiveSetFor(IReadOnlyCollection<CPos> anchors, object owner, int now)
		{
			foreach (var anchor in anchors)
				if (!LiveFor(anchor, owner, now))
					return false;

			return anchors.Count > 0;
		}

		/// <summary>Drop expired holds and holds whose anchor was taken over meanwhile; returns the count.</summary>
		public int Prune(int now, Func<CPos, bool> taken)
		{
			var pruned = 0;
			foreach (var kv in held.ToList())
				if (now >= kv.Value.Until || (taken != null && taken(kv.Key)))
				{
					held.Remove(kv.Key);
					pruned++;
				}

			return pruned;
		}
	}

	/// <summary>
	/// REF-1 (AI_ARCHITECTURE §12.24 v2, DESIGN §19.1b): one refinery-to-anchor claim — the anchor (a resource
	/// spreader, or the centre of a field that has none), the field it belongs to, the claim tier
	/// (1 = first refinery of a field that has none yet, 2 = an additional spreader of an already covered field),
	/// and the field's valuable resource cells so the placement can sit flush to the field.
	/// </summary>
	public readonly struct RefineryAnchorClaim
	{
		public readonly CPos Anchor;
		public readonly CPos FieldCenter;
		public readonly int FieldId;
		public readonly int Tier;
		public readonly IReadOnlyCollection<CPos> ResourceCells;
		readonly int cellCount;

		public bool MatchesField(IReadOnlyCollection<CPos> current) =>
			ReferenceEquals(ResourceCells, current) && cellCount == (current?.Count ?? 0);

		public RefineryAnchorClaim(CPos anchor, CPos fieldCenter, int fieldId, int tier, IReadOnlyCollection<CPos> resourceCells)
		{
			Anchor = anchor;
			FieldCenter = fieldCenter;
			FieldId = fieldId;
			Tier = tier;
			ResourceCells = resourceCells;
			cellCount = resourceCells?.Count ?? 0;
		}
	}

	/// <summary>
	/// Cameo (docs/design/AI_ARCHITECTURE.md §12.13, EX-1): the resource field an expansion planner wants the base
	/// to walk toward. <c>BaseBuilderBotModuleCA</c>'s BaseCrawl placements aim at it when one is published; null
	/// keeps today's behaviour. Providers live in OpenRA.Mods.Cameo and must not be referenced by name here.
	/// </summary>
	public interface IBotExpansionTargetProvider
	{
		CPos? ExpansionTarget { get; }

		/// <summary>Borrowed view of the current planned crawl footprints. Null means no active plan. Read during the current decision only.</summary>
		IReadOnlySet<CPos> CrawlPlannedFootprintCells => null;

		/// <summary>Goes up whenever the planned cells change, also when they later change back; 0 while there is no active plan. A search over several visits tells by it that the plan moved.</summary>
		int CrawlPlanRevision => 0;

		/// <summary>EX-2: the target field is in reach and unclaimed, so a refinery should go there next.</summary>
		bool WantsRefineryAtExpansionTarget { get; }

		/// <summary>ref_park_evaluated_only: the building queue just offered the wanted refinery (the stage ran with a producible refinery and every gate admitted it). The planner counts a stuck re-plan only after such an offer.</summary>
		void RefineryPickOffered()
		{
		}

		/// <summary>CRAWL FULL COMMIT S1 (design 02 section 7), DEV log only: the building queue just sent the placement order of <paramref name="item"/> at <paramref name="cell"/>. <paramref name="type"/> is the queue's placement type name (Building, Defense, Refinery, Fragile, BaseCrawl). The planner writes the row placement_plan from it; it must change nothing. Called only in a DEV build.</summary>
		void PlacementPlanDev(string item, CPos cell, string type, bool placeBuilding, bool advisedDefence, bool refineryClaimed)
		{
		}

		/// <summary>EX-2: how close (cells) to the target a refinery must stand to claim the field.</summary>
		int ExpansionTargetClaimRadius { get; }

		/// <summary>
		/// EX-2c: the field whose resource centre the next refinery should claim. May differ from
		/// <see cref="ExpansionTarget"/> (the crawl aim): any free field already in reach qualifies, so an
		/// outpost yard draws its refinery the moment it can place one instead of waiting to become the
		/// crawl target. Null = claim <see cref="ExpansionTarget"/> (the EX-2 behaviour).
		/// </summary>
		CPos? RefineryClaimTarget { get; }

		/// <summary>MCV-to-yard handoff: the resource field reserved for this specific expansion-yard producer, if any.</summary>
		CPos? RefineryHandoffField(uint producerId) => null;

		/// <summary>Whether a pre-reserved claim belongs to this producer's specific expansion-yard handoff.</summary>
		bool RefineryClaimMatchesHandoff(uint producerId, RefineryAnchorClaim claim) => true;

		/// <summary>Records a producer-bound site failure so a persistently unserviceable handoff can retire after its park window.</summary>
		void RefineryHandoffPlacementFailed(uint producerId) { }

		/// <summary>Clears failed-attempt state after a producer-bound refinery placement is committed.</summary>
		void RefineryHandoffPlacementCommitted(uint producerId) { }

		/// <summary>EXP-REF-TXN-01 (row exp_ref_txn): this producer is an expansion yard whose own field has no refinery standing, ordered or committed. Its queue's refinery pick is then field-matched: it does not wait for the planner's global want, and a refinery queued elsewhere does not satisfy it.</summary>
		bool RefineryHandoffWanted(uint producerId) => false;

		/// <summary>
		/// EXP-REF-TXN-01: the expansion yard this producer's refinery is for. The producer itself when it is a yard; for a shared queue (the player actor under
		/// the Single and Hybrid queue types) the bound yard that is served next, with its cell. No such yard = the producer itself.
		/// </summary>
		uint RefineryHandoffYard(uint producerId, out CPos yardCell)
		{
			yardCell = default;
			return producerId;
		}

		/// <summary>EXP-REF-TXN-01: the gate that held this expansion yard's refinery (for the deadline row). Observation only.</summary>
		void RefineryHandoffBlocked(uint producerId, string blocker) { }

		/// <summary>EXP-REF-TXN-01: the cells of this yard's field when a farther same-field site may be searched now (the flush sites failed); null = not now.</summary>
		IReadOnlyCollection<CPos> RefineryHandoffFartherCells(uint producerId, bool nearTried) => null;

		/// <summary>EXP-REF-EARLY-SEARCH-01: the same cells for a search while the refinery is still in production. Asking takes nothing from the pace of <see cref="RefineryHandoffFartherCells"/>; null = nothing to search.</summary>
		IReadOnlyCollection<CPos> RefineryHandoffEarlyCells(uint producerId) => null;

		/// <summary>EXP-REF-TXN-01: the radius around the yard the farther search scans.</summary>
		int RefineryHandoffFartherRadius => 0;

		/// <summary>EXP-REF-TXN-01: a farther same-field site was ordered for this yard. The handoff ends only when the refinery actor is created there.</summary>
		void RefineryHandoffFartherCommitted(uint producerId, CPos site) { }

		/// <summary>EXP-REF-TXN-01: a flush site was ordered for this yard's refinery (after the claim commit). Observation of the order; the receipt is the actor.</summary>
		void RefineryHandoffOrdered(uint producerId, CPos site) { }

		/// <summary>EXP-REF-TXN-01: a harvester can get from this dock cell to the yard's own field (cheap domain query). False = the farther site is skipped.</summary>
		bool RefineryHandoffSiteReachesField(uint producerId, CPos dock) => true;

		/// <summary>
		/// FE-1 (§12.24, DESIGN §19.1b): the provider enforces one refinery per anchor (resource spreader or spreaderless
		/// field centre). While true the base builder replaces its yard-based refinery cap, OptimalRefineryCount and the
		/// scale-target refinery cap by <see cref="UnclaimedAnchorsInReach"/>, and every refinery is placed through
		/// <see cref="NextRefineryClaim"/>. Default false: no provider (classic) or switch off = unchanged.
		/// </summary>
		bool RefineryLawActive => false;

		/// <summary>FE-1: the number of anchors; the physical ceiling of the refinery count.</summary>
		int RefineryAnchorCount => 0;

		/// <summary>REFINERY-FIRST-01: the resource fields our buildings have reached that hold no friendly refinery, have none on the way there and are safe; <paramref name="anchor"/> = the first in claim order.</summary>
		int RefineryFirstFields(out CPos anchor)
		{
			anchor = default;
			return 0;
		}

		/// <summary>RICH-BANK-01: whether the next refinery of <paramref name="producerId"/> (a yard, see <see cref="RefineryHandoffYard"/>) can be for a reached field that has none. Reads only; unknown = true.</summary>
		bool ReachedFieldUnserved(uint producerId) => true;

		RefineryAnchorClaim? FirstServiceClaim(Func<RefineryAnchorClaim, bool> reserved) => null;
		bool FirstServiceCurrent(RefineryAnchorClaim claim) => false;
		int FirstServiceFieldId(RefineryAnchorClaim claim) => -1;
		bool FirstServiceSameField(RefineryAnchorClaim a, RefineryAnchorClaim b) => a.Anchor == b.Anchor;
		void FirstServiceDefer(RefineryAnchorClaim claim, FirstServiceReleaseReason reason) { }

		/// <summary>FE-1: anchors within building reach that no own refinery serves yet.</summary>
		int UnservedAnchorsInReach => 0;

		/// <summary>FE-1: the resource centre of the anchor's field, the tie-break of the claim placement. Null = none.</summary>
		CPos? RefineryClaimFieldCenter => null;

		/// <summary>
		/// REF-1 (§12.24 v2): the claim the next refinery must serve. <paramref name="near"/> is the ranking origin for an
		/// MCV-requested refinery (the requesting yard) — within each tier the anchor nearest it wins; null = the planner's
		/// own ordering (home first). Null result = no anchor wants a refinery: the caller retries later and must NOT fall
		/// back to the old base placement — a refinery that serves no anchor is exactly what the law forbids.
		/// </summary>
		RefineryAnchorClaim? NextRefineryClaim(CPos? near) => null;

		/// <summary>REF-1: producer-aware claim request. Providers without yard handoffs keep the existing near-only behavior.</summary>
		RefineryAnchorClaim? NextRefineryClaim(uint producerId, CPos? near) => NextRefineryClaim(near);

		/// <summary>
		/// REF-1: a produced refinery was just committed to <paramref name="anchor"/> — it is pending-served until the
		/// building lands (or the pending expires), so another refinery does not claim the same anchor meanwhile.
		/// </summary>
		void RefineryClaimCommitted(CPos anchor) { }

		/// <summary>
		/// REPAIR-B3 (SPEC_2026-10-09 §3): a produced refinery committed to <paramref name="anchor"/> at the actual
		/// placement <paramref name="site"/> — the provider publishes pending coverage for every anchor that site's
		/// docks demonstrably serve, atomically, before another queue evaluates demand. The default bridges to the
		/// legacy single-anchor commit until the caller passes the site.
		/// </summary>
		void RefineryClaimCommitted(CPos anchor, CPos site) => RefineryClaimCommitted(anchor);

		/// <summary>
		/// REPAIR-B3: the queue's site search for <paramref name="anchor"/> failed — the provider parks it
		/// for the bounded claim-fail cooldown so the next claim goes through instead of an unbounded
		/// cancel/requeue cycle on the same deterministic best anchor. Default no-op: providers that
		/// count uncommitted re-offers bound the churn without the signal.
		/// </summary>
		void RefineryClaimPlacementFailed(CPos anchor) { }

		/// <summary>
		/// REPAIR-B3 (lead ruling 2026-10-10): the owner-scoped failure signal — the cooldown binds
		/// <paramref name="owner"/> (the demand whose placement failed), not the anchor's reservation
		/// slot: the demand's whole set is freed at the failure point so a contested anchor recycles
		/// to another demand immediately, while the failing owner's own re-reserve waits out the
		/// cooldown. The default bridges to the owner-blind park until the caller passes the owner.
		/// </summary>
		void RefineryClaimPlacementFailed(CPos anchor, object owner) => RefineryClaimPlacementFailed(anchor);

		/// <summary>
		/// REPAIR-B3 (SPEC §3): the anchors a refinery admitted for <paramref name="anchor"/> is expected
		/// to cover — untaken, not already covered, inside the serve radius of the claim. Callers bind the
		/// whole set atomically via <see cref="TryReserveRefineryAnchors"/> at admission. Default empty:
		/// classic and switch-off bind nothing extra.
		/// </summary>
		IReadOnlyList<CPos> RefineryClaimCoveredAnchors(CPos anchor) => Array.Empty<CPos>();

		/// <summary>
		/// REPAIR-B3: the atomic coverage reservation — one transaction carrying the chosen
		/// <paramref name="site"/>, the validated covered-<paramref name="anchors"/> set, the claimant
		/// <paramref name="owner"/> and the coverage-model <paramref name="modelVersion"/> the set was
		/// computed against. The provider refuses when its model version moved on (the caller must
		/// re-derive the set) or any member is taken/foreign-held — all members commit or none.
		/// <paramref name="modelVersion"/> negative skips the version check (tests, simple callers).
		/// </summary>
		bool TryReserveRefineryAnchors(CPos site, IReadOnlyCollection<CPos> anchors, object owner, int untilTick, int modelVersion = -1) => false;

		/// <summary>
		/// REPAIR-B3: the coverage-model version the provider currently holds — the value callers pass as
		/// <c>modelVersion</c> to <see cref="TryReserveRefineryAnchors"/> so a set derived from
		/// <see cref="RefineryClaimCoveredAnchors"/> is refused if the model re-planned in between.
		/// Negative = no versioned model (classic, switch off).
		/// </summary>
		int RefineryCoverageModelVersion => -1;

		/// <summary>REPAIR-B3: release <paramref name="owner"/>'s hold on every member — idempotent; returns released count.</summary>
		int ReleaseRefineryAnchors(IReadOnlyCollection<CPos> anchors, object owner) => 0;

		/// <summary>
		/// REPAIR-B3: release EVERY anchor <paramref name="owner"/> holds — the teardown call for
		/// cancellation/expiry/unbind/commit: the set reserved at admission may have drifted by
		/// release time (members taken, covered, or re-modelled elsewhere), so releasing by owner
		/// cannot leak a member a recomputed set forgot. Idempotent; returns the count released.
		/// </summary>
		int ReleaseRefineryAnchors(object owner) => 0;

		/// <summary>REPAIR-B3: every member of the set is live-held by exactly this owner and untaken.</summary>
		bool RefineryAnchorsReserved(IReadOnlyCollection<CPos> anchors, object owner) => false;

		/// <summary>
		/// REPAIR-B3 (SPEC §52): anchors whose coverage verdict is still UNKNOWN under the probe budget —
		/// they must not count as unclaimed (that would queue a duplicate) nor as served. While this is
		/// nonzero the model has deferred evaluation outstanding.
		/// </summary>
		int RefineryCoveragePendingAnchors => 0;

		/// <summary>
		/// REF-1: anchors claimable right now — unserved, not parked, not pending. The production gate:
		/// a refinery is allowed only while this exceeds the in-flight refinery count, never by comparing global totals
		/// (a duplicate at home must not eat the quota of a forward anchor). The first-refinery fallback claim (an
		/// unserved anchor beyond reach, claimed when nothing else is) counts too, so the first refinery is never
		/// cap-blocked.
		/// </summary>
		int UnclaimedAnchorsInReach => 0;

		/// <summary>
		/// G-REF-1 (CONSOLIDATE_FINISH_ROW_G_BRIEF_01_G_REF_1): the claim order the last replan kept, minus the anchors that are blocked right now (a reservation, a
		/// pending commit, a park or the field gate), read live. Never above <see cref="UnclaimedAnchorsInReach"/> between replans except when a hold expires (then it
		/// rises back at most to it); it never counts an anchor the last replan did not list. Read by the refinery law only while the base builder's RefInFlightUnbound flag is on.
		/// </summary>
		int UnclaimedAnchorsInReachLive => 0;

		/// <summary>REF-LEARN-01: the provider is armed. Absent or off keeps the original tier target path.</summary>
		bool RefineryLearnActive => false;

		/// <summary>REF-LEARN-01: the learned BASE tier target (tier 1 = basic, 2 = radar, 3 = tech centre), starting at the 2/4/6 baseline, bounded to +-2. The caller applies the personality percent and the clamp on top.</summary>
		int RefineryLearnTierBase(int tier) => tier * 2;

		/// <summary>
		/// REF-1 B1 (§12.24 v2): the name of the cheapest crawl-eligible building the planner wants produced while
		/// the crawl target's field sits beyond reach and no anchor is claimable — the crawl's own supply, instead of
		/// power demand's accident. Null = no want (classic, switch off, nothing to do).
		/// </summary>
		string WantedLinkBuilding => null;

		/// <summary>Concrete unqueued crawl consumer awaiting A5 relief, if any.</summary>
		CrawlPowerWait WaitingCrawlPower => null;

		/// <summary>CRAWL-FRONT-01 F1 (row crawl_link_need): any legal link ready in a Building queue is crawl-placed, and the crawl power exemption stands down. False = the previous behaviour.</summary>
		bool CrawlLinkNeed => false;

		/// <summary>CRAWL-FRONT-01 F1 (F2 exit): the published want is the link the none-bound exit chose (no filler for crawl.pause_bound_ticks). The crawl power exemption then admits it although the row stood it down. False = never.</summary>
		bool CrawlLinkNoneBound => false;

		/// <summary>
		/// G-REF-2 FX3 (placement only): the last admitted link while the replan admits none and the item is still in an own queue for the same, unparked, unreleased target.
		/// Read ONLY by the placement classification (lawLink); no purchase path reads it, so a carry can never buy a link. Null = no carry (default, switch off).
		/// </summary>
		string CarriedLinkBuilding => null;

		/// <summary>
		/// G-REF-2: the flush owner's verdict for the claim field `claimFieldId` (the <see cref="RefineryAnchorClaim.FieldId"/> id space) and refinery `actorType`, with the
		/// statically legal cells added to `legal`. Pending (default, switch off, other type, no finished scan) = the placer's old scan runs.
		/// </summary>
		RefineryFlushVerdict RefineryFlushVerdictFor(int claimFieldId, string actorType, List<RefineryFlushCell> legal, out bool capped)
		{
			capped = false;
			return RefineryFlushVerdict.Pending;
		}

		/// <summary>G-REF-2: the placer's NOW test failed on this statically legal cell; the owner re-tests it statically (traffic never flips the verdict).</summary>
		void RefineryFlushNowFailed(int claimFieldId, CPos cell) { }

		/// <summary>REF-SITE-PROTECT-01: adds to `into` what must stay free at each field in demand that still waits for its refinery (its best legal site, or its gap rings). Default: nothing.</summary>
		void RefSiteProtect(RefSiteProtectCA into) { }

		/// <summary>
		/// MATCH_LOG_ROWS_02 (DEV rows only; no rule reads it): the best legal refinery site the flush-site owner knows now for this claim field, from its last
		/// finished scan, and that site's gap to the field. No scan is started. Default: unknown.
		/// </summary>
		bool RefSiteBest(int claimFieldId, out CPos site, out int gap)
		{
			site = default;
			gap = -1;
			return false;
		}

		// Eligible, unserved field centers in the planner's existing rolling window.
		IReadOnlyList<(int Field, CPos Center)> CrawlNextFields => Array.Empty<(int, CPos)>();

		/// <summary>ZERG-CRAWL-GOAL-01: the center of the committed crawl goal, also while no link is wanted; null = no goal stands.</summary>
		CPos? CrawlCommittedGoal => null;

		/// <summary>ZERG-CRAWL-GOAL-01: at the last plan every legal crawl link of this bot was a creep colony.</summary>
		bool CrawlColonyOnly => false;

		IEnumerable<CPos> ForwardFields => CrawlNextFields.Select(f => f.Center);

		/// <summary>
		/// REF-1 B1: the crawl aim refined to the target field's resource cell nearest our frontier — every building
		/// placed to close the gap. Null = <see cref="ExpansionTarget"/> (the field centre) remains the aim.
		/// </summary>
		CPos? CrawlTargetEdge => null;

		/// <summary>
		/// TF-1 (bounded optional crawl supply): the frontier anchor — the provider's own building
		/// cell nearest <see cref="CrawlTargetEdge"/>. A bounded crawl placement searches its annulus
		/// around this cell instead of the yard centre, so an admitted link must land forward of the
		/// frontier. Null outside the law or the switch-off path.
		/// </summary>
		CPos? CrawlFrontierAnchor => null;

		/// <summary>
		/// crawl_advance_only (CRAWL-LONG-01): a crawl placement toward the published aim must strictly reduce the distance from the own buildable-area frontier to the aim,
		/// searching around the frontier cell; a link with no forward cell is placed at a base cell instead and reported with <see cref="CrawlLinkNoAdvance"/>. False = unchanged.
		/// </summary>
		bool CrawlAdvanceOnly => false;

		/// <summary>
		/// crawl_advance_search (CR-013): the forward test runs inside the candidate search, on the resolved placement variant's footprint, and the search continues past a legal cell that does not
		/// advance (bounded). Needs <see cref="CrawlAdvanceOnly"/>. False = the first legal cell is the only candidate.
		/// </summary>
		bool CrawlAdvanceSearch => false;

		/// <summary>
		/// crawl_advance_search liveness bound (CR-013 successor 4, Opus F1(b)): the ticks without a found cell after which a search that only keeps blocked or re-queued cells ends in the proven verdict and the
		/// target parks. The park knob's own length, not a new constant. 0 = no bound (outside the law, classic).
		/// </summary>
		int CrawlSearchBoundTicks => 0;

		/// <summary>
		/// CRAWL-FIX-E X6 (row crawl_exhausted_keep_cash, ablation crawl_link_probe): the queue probes the forward search before it claims the crawl link, and a proven exhaustion keeps the cash
		/// (the claim of the crawl want is refused; the QUEUE-BUSY rescue takes the lane). Needs <see cref="CrawlAdvanceSearch"/>. False = no probe, the link is claimed as before.
		/// </summary>
		bool CrawlExhaustedKeepCash => false;

		/// <summary>
		/// CRAWL-LINK-01 F1 (ablation row crawl_link_probe_veto; PLAYTEST_20261210_6V6_BEHAV_RCA_01 A, F-A1): a crawl link the probe proved exhausted is never bought. K1 (the start with nothing else
		/// feasible) no longer admits it and the target parks at the claim. Needs <see cref="CrawlExhaustedKeepCash"/>. False = K1 as before.
		/// </summary>
		bool CrawlLinkProbeVeto => false;

		/// <summary>crawl_ally_anchor (light team crawl): the visible allied buildable-area buildings are part of the crawl frontier (allybuild is on). False = own frontier only.</summary>
		bool CrawlAllyAnchor => false;

		/// <summary>crawl_advance_only: the wanted link had no cell that advances the frontier; the provider parks the crawl target so the want ends.</summary>
		void CrawlLinkNoAdvance()
		{
		}

		/// <summary>
		/// TF-1: the atomic admission gate for the published <see cref="WantedLinkBuilding"/>. The
		/// queue calls it just before its StartProduction order: the first queue through holds the
		/// pending claim and may proceed; a second queue in the same window is refused — the
		/// published want alone admits nothing. The claim becomes paid only once the item is
		/// observed in the claimant's production queue; an intent that never arrives drops
		/// uncharged. Default admit (classic / switch-off providers leave admission unchanged).
		/// </summary>
		bool TryClaimCrawlLink(object owner, string item, int cost) => true;

		/// <summary>
		/// CRAWL FULL COMMIT S3 (D5, one link per admission): the queue reports that it issued the StartProduction order of <paramref name="item"/>. The planner marks its
		/// current admission as used when the item is the published <see cref="WantedLinkBuilding"/>. Default: nothing (classic / switch-off providers).
		/// </summary>
		void NoteCrawlLinkOrdered(object owner, string item) { }
		bool OrderedColonyLink(ProductionQueue queue, string item) => false;

		/// <summary>
		/// CRAWL-SAFETY (FINDINGS_2026-10-12 S3): the name of the armed building the planner wants at the
		/// crawl frontier before the next link — published while a contested front has no defence cover.
		/// Null = none (classic, switch off, or the front is covered).
		/// </summary>
		string WantedFrontDefence => null;

		/// <summary>
		/// CRAWL-SAFETY: the cell <see cref="WantedFrontDefence"/> aims at — the crawl frontier anchor the
		/// defence must stand beside. Null = no want.
		/// </summary>
		CPos? FrontDefenceCell => null;

		/// <summary>
		/// CRAWL-SAFETY: the atomic admission gate for <see cref="WantedFrontDefence"/> — the same contract
		/// as <see cref="TryClaimCrawlLink"/>: one front defence in flight at a time, a second queue in the
		/// same window is refused. Default admit (classic / switch-off providers leave admission unchanged).
		/// </summary>
		bool TryClaimFrontDefence(object owner, string item, int cost) => true;

		/// <summary>
		/// REF-1 B2: the name of the cheapest currently-buildable provider of a due construction MCV's missing
		/// prerequisite (td_gdi: the repair facility). Null = none — the MCV is producible or none is due.
		/// </summary>
		string WantedMcvPrerequisite => null;

		/// <summary>
		/// REF-1 B4: anchors with no serving refinery whose field edge sits beyond building reach — the law's
		/// expansion-nudge condition ("all anchors in reach served and unserved anchors exist beyond reach").
		/// </summary>
		int UnservedAnchorsBeyondReach => 0;

		/// <summary>
		/// ECON-A-FIX (R6): the claim a bound demand's refinery would take — ranked from <paramref name="near"/>
		/// with <paramref name="futureProviderTiles"/> (the committed yard's footprint) counting as part of the
		/// frontier, so an outpost beyond today's reach still reserves its anchor — the reach-only quota must not
		/// gate a field the demand's own yard will open. Null = nothing claimable for it, or the law is off.
		/// </summary>
		RefineryAnchorClaim? DemandRefineryClaim(CPos near, IReadOnlyCollection<CPos> futureProviderTiles) => null;

		/// <summary>
		/// ECON-A-FIX (R6): take or refresh <paramref name="owner"/>'s hold on <paramref name="anchor"/> until
		/// <paramref name="untilTick"/> — refused while another owner holds it live or the anchor is already taken
		/// (served, parked, pending). Callers renew the hold while the bound item is still queued.
		/// </summary>
		bool TryReserveRefineryAnchor(CPos anchor, object owner, int untilTick) => false;

		/// <summary>
		/// ECON-A-FIX (R6): <paramref name="owner"/>'s hold on <paramref name="anchor"/> is live and the anchor is
		/// still untaken — the only case where a placement re-adopts the reserved anchor instead of a fresh claim.
		/// </summary>
		bool RefineryAnchorReserved(CPos anchor, object owner) => false;

		/// <summary>
		/// ECON-A-FIX (R6): <paramref name="owner"/> releases its hold early (demand expiry, binding unwind). A
		/// committed anchor's hold is cleared by <see cref="RefineryClaimCommitted"/> instead.
		/// </summary>
		void ReleaseRefineryAnchor(CPos anchor, object owner) { }

		/// <summary>
		/// REF-2 P1a (retained-refinery fallback, Sol disposition 5FB81294): poll the per-(producer, item)
		/// widened-site episode — the Stage-2 fallback that runs after every preferred
		/// <see cref="NextRefineryClaim"/> offer fails. The provider owns the scan state; each call resumes
		/// the episode under its frozen pass snapshot and may consume up to the provider's per-sweep cell
		/// budget. A <see cref="RefineryFallbackOutcome.Site"/> verdict's ordering is globally established
		/// before it is returned — never an approximate early-pop. Default NoUniverse: the provider offers
		/// no widened domain.
		/// </summary>
		RefineryFallbackOutcome PollRefineryFallbackSite(Actor producer, string item, bool distanceToBaseIsImportant, out CPos? site)
		{
			site = null;
			return RefineryFallbackOutcome.NoUniverse;
		}

		/// <summary>
		/// REF-2 P1a (BF5B8247(c)/6722A484): the cancel arm's live re-verification — true only
		/// while an issued <see cref="RefineryFallbackOutcome.Exhausted"/> certificate still
		/// matches the live world (stamped coherence atoms pairwise-equal AND no covered event
		/// since issue). An Exhausted outcome may NEVER drive a cancellation without this
		/// returning true at the cancellation point. Default false — no certificate, never
		/// authorized — fails closed.
		/// </summary>
		bool RefineryFallbackCertificateCurrent(Actor producer, string item) => false;

		/// <summary>
		/// REF-2 P1a: a produced refinery committed at <paramref name="site"/> picked by the widened
		/// fallback — the provider publishes pending coverage for exactly the anchors that site's serve
		/// radius covers (the same site-coverage law as <see cref="RefineryClaimCommitted(CPos, CPos)"/>);
		/// no offered anchor exists, so nothing else is pending-marked or released. Default no-op.
		/// </summary>
		void RefinerySiteCommitted(CPos site) { }

		/// <summary>
		/// REFSCAN D-5 (design _12 sec 2): the site-search knobs. Default: search off — CONTROL and every
		/// provider without the switch keep the claim ladder and the fallback poll exactly as today.
		/// </summary>
		RefinerySiteSearchSettings RefinerySiteSearch => default;

		/// <summary>
		/// REFSCAN sec 3.3 O-2 (F7, R1): exactly the claims <see cref="NextRefineryClaim"/> would offer now, in
		/// its order — the same claim order, the same blocked/committed filters, and every anchor whose offer
		/// streak would park it (<c>streak + 1 &gt; RefineryClaimFailAttempts</c>) left out. Writes nothing:
		/// no removal, no streak write, no park. Default empty.
		/// </summary>
		IReadOnlyList<RefineryAnchorClaim> PeekRefineryClaims(CPos? near) => Array.Empty<RefineryAnchorClaim>();

		// True when the next poll also needs an indivisible coherence sweep or forced drain.
		bool RefineryPollIsAtomic(Actor producer, string item) => true;

		bool RefineryClaimCurrent(RefineryAnchorClaim claim) => false;

		/// <summary>
		/// REFSCAN sec 3.3 O-3: the widened poll under an explicit per-call cell budget (the search charges
		/// it against its visit units). <paramref name="terminalSweep"/> adds the terminal tier's same-tick
		/// coherence sweep on top (the search asks for it only in the deadline phase). Default: the provider's
		/// own per-sweep budget.
		/// </summary>
		RefineryFallbackOutcome PollRefineryFallbackSite(Actor producer, string item, bool distanceToBaseIsImportant,
			int cellBudget, bool terminalSweep, out CPos? site) => PollRefineryFallbackSite(producer, item, distanceToBaseIsImportant, out site);

		/// <summary>
		/// REFSCAN sec 3.2: the class-1 gap rank of a top-left — the minimum Chebyshev distance from any footprint
		/// tile to a declared resource cell (the widened scan's own metric). Default int.MaxValue (no rank cells).
		/// </summary>
		int RefineryResourceGap(string item, CPos topLeft) => int.MaxValue;

		/// <summary>
		/// REFSCAN sec 3.3 R: the reach providers for the seeded samples, ActorID order — each centre with the
		/// Chebyshev reach (cells) a legal top-left can lie from it. Default: none (no samples drawn).
		/// </summary>
		void RefinerySearchProviders(Actor producer, string item, List<(CPos Center, int Reach)> into) { }

		/// <summary>
		/// REF-DEMAND-01 (row ref_demand): friendly spacing is enforced on law refinery sites. Default false: no provider, classic or the switch off
		/// keep every placement path unchanged.
		/// </summary>
		bool RefinerySpacingActive => false;

		/// <summary>
		/// REF-DEMAND-01: the spacing tier of a refinery top-left against every friendly (own or allied) refinery —
		/// <see cref="RefineryDemand.SpacingAllowed"/>, <see cref="RefineryDemand.SpacingFallbackOnly"/> (legal only at the fallback spacing, for a
		/// zone whose full-spacing search found no site) or <see cref="RefineryDemand.SpacingRefused"/>. Default: allowed.
		/// </summary>
		int RefinerySiteSpacingTier(CPos topLeft) => RefineryDemand.SpacingAllowed;
	}

	/// <summary>
	/// REF-2 P1a (retained-refinery fallback, amended per BF5B8247(c)/6722A484): the widened
	/// Stage-2 verdict for a held (producer, item) pair. Site = the episode's globally nearest
	/// still-legal cell under its declared snapshot, safe to commit site-only via
	/// <see cref="IBotExpansionTargetProvider.RefinerySiteCommitted"/>; Deferred = the bounded
	/// enumeration or pick revalidation is still mid-pass, the relaxation ladder advanced a
	/// tier, or a drained terminal pass holds for its re-list epoch (resume next sweep);
	/// NoSite = the pass drained and every candidate failed pick-time revalidation — a
	/// drained-scan verdict, not a live-emptiness proof; NoUniverse = the declared reach
	/// domain enumerated no cells — an empty provider domain is NEVER an exhaustion proof;
	/// Exhausted = a terminal-tier whole-map pass drained coherently under a declared
	/// provider domain with no legal cell — the ONLY outcome carrying a cancellation
	/// certificate, and even then cancellation requires
	/// <see cref="IBotExpansionTargetProvider.RefineryFallbackCertificateCurrent"/> to still
	/// hold at the cancel point. A no-provider pass can NEVER produce Exhausted.
	/// </summary>
	public enum RefineryFallbackOutcome { Site, Deferred, NoSite, NoUniverse, Exhausted }

	/// <summary>
	/// REF-1 B4: the expansion nudge. Under the refinery law the old raw refinery total
	/// (<c>numRef &gt;= InititalMinimumRefineryCount + AdditionalMinimumRefineryCount</c>) is replaced by coverage:
	/// fire when every anchor in reach is served and unserved anchors still exist beyond reach. Classic and
	/// switch-off keep the refinery-count test verbatim.
	/// </summary>
	public static class RefineryLawNudge
	{
		public static bool Due(IBotExpansionTargetProvider law, int refineryCount, int refineryMinimum) =>
			law != null
				? law.UnservedAnchorsInReach == 0 && law.UnservedAnchorsBeyondReach > 0
				: refineryCount >= refineryMinimum;
	}

	/// <summary>
	/// REF-1 silo containment (maintainer report 2026-10-04): the classic "head room for resource
	/// storage" priority override fires whenever resources exceed 80% of capacity — under the law a
	/// healthy refinery economy stays above 80% permanently, so the override won every pick and
	/// spammed silos. Under the law a silo is wanted only at &gt;95% capacity with none already in
	/// production; classic and switch-off keep the plain 80% test.
	/// </summary>
	public static class RefineryLawSilo
	{
		public static bool Wanted(bool lawActive, int resources, int capacity, bool siloInProduction) =>
			lawActive
				? resources > 0.95 * capacity && !siloInProduction
				: resources > 0.8 * capacity;
	}

	/// <summary>
	/// REF-1 silo containment, placement side (B1 maintainer ruling): a crawl placement must extend the
	/// buildable area, so under the law only buildings with GivesBuildableArea may take the organic
	/// BaseCrawl roll. The predicate is checked before the roll's random draw — a law-blocked building
	/// consumes no randoms (determinism: the draw count must not depend on which building is produced).
	/// Classic and switch-off keep the unfiltered roll.
	/// </summary>
	public static class RefineryLawCrawlRoll
	{
		public static bool LegalLink(bool lawActive, ActorInfo actorInfo, bool matchArea = false) =>
			!lawActive || CreepLinkCA.Extends(actorInfo, matchArea);
	}
}
