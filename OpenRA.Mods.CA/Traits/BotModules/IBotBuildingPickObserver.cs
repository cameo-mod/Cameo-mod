#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BUILD-ALL-B, DEV only: record-only observer of the staged base-build planner. Implemented by the DEV player telemetry (OpenRA.Mods.Cameo.Dev);
	/// this assembly does not reference it by name. Every call site is compiled out of a release build (Conditional CAMEO_DEV_LOGGING), and the
	/// planner never reads anything back, so an absent observer leaves behaviour bit-identical.
	/// </summary>
	public interface IBotBuildingPickObserver
	{
#if CAMEO_DEV_LOGGING
		void BuildingVisit(Player owner, int tick, OpenRA.Mods.Common.Traits.ProductionQueue queue) { }
		void BuildingOrder(Player owner, int tick, OpenRA.Mods.Common.Traits.ProductionQueue queue, string buyer, string candidate, string stage) { }
#endif

		/// <summary>The planner admitted <paramref name="actor"/> (the start: the candidate, or the power plant A5 swapped in) from <paramref name="stage"/>.</summary>
		void BuildingPicked(Player owner, int tick, string actor, string stage, string candidate, int bank);

		/// <summary>Test A6 refused a start the waiver did not cover (the caller rate-limits per name).</summary>
		void BuildingA6Held(Player owner, int tick, string actor, string stage, int bank, int cost);

		/// <summary>M8 B1 shadow (M8-1, DEV only): an S2 or S7 candidate the armed set let through, with the old A6 result. <paramref name="reason"/> is refinery_a6 or s2b_a6.
		/// The row records the A6 gate, not the start: the duplicate-demand guard or the A7 claim may still refuse the candidate. The caller rate-limits per name.</summary>
		void BuildingB1Shadow(Player owner, int tick, string actor, string stage, string reason, bool wouldRefuseToday, int bank, int cost) { }

		/// <summary>M8 B5 shadow (DEV only): an S1, S3, S5, S6, S8 or S10 candidate the armed set let through, with the old A6 result. <paramref name="reason"/> is b5_a6.
		/// Same contract as BuildingB1Shadow: the row records the A6 gate, not the start, and the caller rate-limits per name.</summary>
		void BuildingB5Shadow(Player owner, int tick, string actor, string stage, string reason, bool wouldRefuseToday, bool oldWaived, int bank, int cost) { }

		/// <summary>The wanted-refinery helper returned no refinery; <paramref name="gate"/> names the first gate that held it (the observer rate-limits).</summary>
		void RefineryHeld(Player owner, int tick, string gate, int refineries, string queue);

		/// <summary>bb_skip: a listed type <paramref name="queue"/> can build, with no copy, was not started. <paramref name="reason"/> is offered_rejected (the walk offered it at
		/// <paramref name="stage"/>; <paramref name="detail"/> says why it was rejected) or not_offered (<paramref name="stage"/> returned; <paramref name="detail"/> says why).
		/// The observer dedupes per (player, queue, type) and rate-limits.</summary>
		void BuildingSkipped(Player owner, int tick, string actor, string queue, string stage, string reason, string detail);

		/// <summary>REF2-FIRST-01 (row ref2_verdict): the second-refinery gate's verdict when a radar or 2nd production start was asked for: held_radar, held_prod2 (<paramref name="detail"/> = the
		/// actor), due, not_due (<paramref name="detail"/> = why) or bound_expired. The observer dedupes on a changed verdict and rate-limits. Default: ignored.</summary>
		void Ref2Verdict(Player owner, int tick, string verdict, string detail, int refineries, string queue) { }

		/// <summary>REF-TIER-01 (row ref_tier): the refinery target floor's state: <paramref name="verdict"/> = met, below_target, below_no_anchor (the map caps it) or off; <paramref name="detail"/> = refineries,
		/// target, personality percent, radar, tech and anchor flags. The observer writes one row per changed (verdict, detail, queue) and never repeats. Default: ignored.</summary>
		void RefTierVerdict(Player owner, int tick, string verdict, string detail, int target, int refineries, string queue) { }

		/// <summary>G-REF-0 (row ref_owner_shadow): the refinery law's inputs next to the counts of RefineryInFlightCA. <paramref name="gate"/> = law (the law branch of HasMaxRefineriesFor
		/// answered), faction_first_bypass or build_all_b_bypass. <paramref name="unclaimed"/> = the law's UnclaimedAnchorsInReach (-1 = no law); <paramref name="headOnlyUsed"/> = the in-flight count
		/// the law used (at a bypass: the count it would use); <paramref name="doneItems"/> = READY refinery items in the queues; <paramref name="orderMarker"/> = the per-item "placement order sent" marker
		/// was readable. The caller writes one row per change of these values per (gate, candidate). Default: ignored.</summary>
		void RefOwnerShadow(Player owner, int tick, string gate, string candidate, string caller, bool plannerWants, int unclaimed, int headOnlyUsed, int headOnly, int all, int bound, int unbound, int doneItems,
			bool orderMarker, bool verdictNow, bool verdictUnbound) { }

		/// <summary>CONSOLIDATE-03 P1 bb_decide: one arbiter walk of <paramref name="queue"/>: the start (empty = no pick), its stage and deciding named rule, the S8 offers, and the
		/// refusals (count and "stage:name:reason" summary). The caller dedupes per queue.</summary>
		void BuildingDecided(Player owner, int tick, string queue, bool sustained, int bank, int tierLine, string actor, string stage, string decider, int s8Offers, int refusalCount, string refusals);
	}
}
