#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL_FULL_COMMIT_DESIGN_02 slice S3, part a: the pure rules of D5 (contested-front admission). The NW 1v1 showed every gate admitting on a narrow input: the threat at two
	/// points, the cover at the frontier (a tower at the crawl's own head lifted the parity gate), the enemy army as last seen. D5 feeds the same gates honest inputs: the highest
	/// remembered threat along the route, the cover at the aim, and the enemy's recent peak. The planner reads it behind the rows crawl_admission_corridor, crawl_cover_aim
	/// and crawl_admission_each_link (ExpansionPlannerBotModule.CrawlAdmissionGate). Pure and world-free, integer maths, no random draw.
	/// </summary>
	public static class CrawlAdmissionRule
	{
		// ---- learned knobs (design section 6): names, priors and safety bounds ----

		public const string PeakHoldKnob = "crawl.enemy_peak_hold_ticks";
		public const int PeakHoldPriorTicks = 1500;
		public const int MinPeakHoldTicks = 500;
		public const int MaxPeakHoldTicks = 4000;

		public const string SampleNodesKnob = "crawl.corridor_sample_nodes";
		public const int SampleNodesPrior = 8;
		public const int MinSampleNodes = 4;
		public const int MaxSampleNodes = 16;

		public static int ClampPeakHoldTicks(int ticks) => Math.Clamp(ticks, MinPeakHoldTicks, MaxPeakHoldTicks);
		public static int ClampSampleNodes(int nodes) => Math.Clamp(nodes, MinSampleNodes, MaxSampleNodes);

		// Ruling B1 (b): the route reading counts only memory this recent. The bounds are safety clamps: at least one planner knob refresh, at most the scout danger decay.
		public const string MemoryTicksKnob = "crawl.corridor_memory_ticks";
		public const int MemoryTicksPrior = 1500;
		public const int MinMemoryTicks = 250;
		public const int MaxMemoryTicks = 7500;

		public static int ClampMemoryTicks(int ticks) => Math.Clamp(ticks, MinMemoryTicks, MaxMemoryTicks);

		// The longest pause of crawl_pause_bound (prior = the difficulty-scaled CrawlMaxPause, 750..2250). The bounds are safety clamps: at least one plan, and never so long
		// that a refused goal is held instead of parked. A prior of 0 or less (the bound switched off in yaml) stays 0 and is not learned.
		public const string PauseBoundKnob = "crawl.pause_bound_ticks";
		public const int MinPauseBoundTicks = 250;
		public const int MaxPauseBoundTicks = 4500;

		public static int ClampPauseBoundTicks(int ticks) => Math.Clamp(ticks, MinPauseBoundTicks, MaxPauseBoundTicks);

		// The radius of the own defence cover the crawl's safety gate reads at the frontier and at the aim (prior FrontCoverRadiusCells).
		public const string FrontCoverRadiusKnob = "crawl.front_cover_radius_cells";
		public const int MinFrontCoverRadius = 4;
		public const int MaxFrontCoverRadius = 20;

		public static int ClampFrontCoverRadius(int cells) => Math.Clamp(cells, MinFrontCoverRadius, MaxFrontCoverRadius);

		// ---- ruling B1 (a): what decided the contested-front step (DEV row crawl_admission, field decided_by) ----

		public const string SourceNone = "none";
		public const string SourceEnds = "ends";
		public const string SourceAimCover = "aim_cover";
		public const string SourceCorridorGuarded = "corridor_guarded";
		public const string SourceCorridorEscort = "corridor_escort";

		/// <summary>
		/// Ruling B1 (a): the route reading matters only where it exceeds the threat at the two ends (the ends already had their own test). It never holds the link: the caller
		/// asks for an escort when the guard does not outweigh it, and the link goes on.
		/// </summary>
		public static bool CorridorBeyondEnds(int endsThreat, int corridorThreat) => corridorThreat > Math.Max(0, endsThreat);

		/// <summary>The decided-by value of a route reading that exceeds the ends: an escort is asked for when the guard does not outweigh it.</summary>
		public static string CorridorSource(int guard, int corridorThreat, int guardPercent) =>
			ExpansionPlannerBotModule.FrontGuardAdmits(guard, corridorThreat, guardPercent) ? SourceCorridorGuarded : SourceCorridorEscort;

		// ---- D5 (i), interim until the enemy estimate is live: the enemy's remembered army, held at its recent peak ----

		/// <summary>The held peak of one enemy's remembered army value. Default = nothing seen yet.</summary>
		public readonly struct Peak
		{
			public readonly long Value;
			public readonly int Tick;
			public readonly bool Set;

			public Peak(long value, int tick)
			{
				Value = Math.Max(0, value);
				Tick = tick;
				Set = true;
			}
		}

		/// <summary>
		/// The peak after this reading: a reading at or above the held peak replaces it; a lower one leaves it until the peak is older than the hold, then the reading takes over.
		/// So a remembered army that fades from the fog memory keeps counting for the hold time, and never longer. Negative readings count as 0.
		/// </summary>
		public static Peak NotePeak(in Peak held, long rememberedNow, int tick, int holdTicks)
		{
			var now = Math.Max(0, rememberedNow);
			if (!held.Set || now >= held.Value || (long)tick - held.Tick > ClampPeakHoldTicks(holdTicks))
				return new Peak(now, tick);

			return held;
		}

		/// <summary>The strength the gates read: the larger of the reading and the held peak.</summary>
		public static long EnemyStrength(in Peak held, long rememberedNow) => Math.Max(Math.Max(0, rememberedNow), held.Set ? held.Value : 0);

		// ---- D5 verdict ----

		public const string Admit = "admit";
		public const string Corridor = "corridor";
		public const string Presence = "presence";
		public const string Parity = "parity";

		/// <summary>The inputs of one admission check. All are values the planner already holds or reads through the fog-honest providers.</summary>
		public readonly struct Inputs
		{
			/// <summary>D5 (ii): the highest remembered threat on the sampled route nodes from the frontier to the goal (0 = none).</summary>
			public readonly int CorridorThreat;

			/// <summary>The own guard value at the frontier.</summary>
			public readonly int Guard;

			/// <summary>The percent of the threat the guard must reach (FrontGuardPercent).</summary>
			public readonly int GuardPercent;

			/// <summary>D5 (iv): the own defence cover at the AIM, the cell the next link lands on. Not at the frontier: a tower at the crawl's own head does not cover the next link.</summary>
			public readonly int CoverAtAim;

			/// <summary>The cover value that counts as covered (FrontCoverMinValue; 0 = cover is not used).</summary>
			public readonly int CoverMin;

			/// <summary>D5 (iii): the goal's presence mode is yield (the enemy holds the field and outmatches us).</summary>
			public readonly bool PresenceYields;

			/// <summary>D5 (iv): own (team) strength against <see cref="EnemyStrength"/>, per cent.</summary>
			public readonly int ParityRatioPct;

			/// <summary>The parity floor per cent (learned; 0 = the gate is off).</summary>
			public readonly int ParityFloorPct;

			public Inputs(int corridorThreat, int guard, int guardPercent, int coverAtAim, int coverMin, bool presenceYields, int parityRatioPct, int parityFloorPct)
			{
				CorridorThreat = corridorThreat;
				Guard = guard;
				GuardPercent = guardPercent;
				CoverAtAim = coverAtAim;
				CoverMin = coverMin;
				PresenceYields = presenceYields;
				ParityRatioPct = parityRatioPct;
				ParityFloorPct = parityFloorPct;
			}
		}

		/// <summary>The next link lands inside existing defence cover.</summary>
		public static bool CoveredAtAim(in Inputs i) => i.CoverMin > 0 && i.CoverAtAim >= i.CoverMin;

		/// <summary>
		/// "admit", or the input that makes the front contested. First hit wins: corridor (threat on the route that the guard does not outweigh, and the aim is not covered),
		/// presence (the goal yields), parity (under the floor, and the aim is not covered). Cover at the aim lifts the corridor and parity tests, as MIDDLE-01 meant; it never lifts
		/// a yield.
		/// </summary>
		public static string Verdict(in Inputs i)
		{
			var covered = CoveredAtAim(i);
			if (!covered && !ExpansionPlannerBotModule.FrontGuardAdmits(i.Guard, i.CorridorThreat, i.GuardPercent))
				return Corridor;

			if (i.PresenceYields)
				return Presence;

			if (!covered && !ExpansionPlannerBotModule.ArmyParityAdmits(i.ParityRatioPct, i.ParityFloorPct))
				return Parity;

			return Admit;
		}

		public static bool Admits(in Inputs i) => Verdict(i) == Admit;

		// ---- D5 "when it runs": once per plan and at each crawl placement, cached between threat changes; one link per admission ----

		/// <summary>The cached verdict of a plan may be reused at a placement only for the same goal and aim and while no new threat sighting has arrived (the threat map's change counter).</summary>
		public static bool CacheValid(int cachedGoal, CPos cachedAim, int cachedThreatVersion, int goal, CPos aim, int threatVersion) =>
			cachedGoal == goal && cachedAim == aim && cachedThreatVersion == threatVersion;

		/// <summary>One link per admission: an admission that already paid for a link wants no second one. <paramref name="paidAdmission"/> = the id of the admission the last link was bought under (-1 = none).</summary>
		public static bool AdmissionOpen(int admission, int paidAdmission) => admission >= 0 && admission != paidAdmission;

		/// <summary>The id of the next admission: 0 after none, then counting up; it wraps to 0 and never goes negative.</summary>
		public static int NextAdmission(int admission) => admission < 0 || admission == int.MaxValue ? 0 : admission + 1;

		// ---- the early re-plan of one link per admission (Orchestrator ruling on S3-f: no slowdown) ----

		public const int OrderNone = 0;
		public const int OrderIssued = 1;
		public const int OrderInProduction = 2;

		/// <summary>
		/// The watch on the one ordered link. Issued: the order is not in the queue yet. InProduction: it was seen there. The watch fires once, when a link that was seen in
		/// production is no longer in the queue (placed or cancelled); the planner then plans at once, so the next link gets its fresh safety pass without waiting for the
		/// regular plan. An order never seen within <paramref name="giveUpTicks"/> ends the watch without firing (the regular plan handles it). At most one fire per order.
		/// </summary>
		public static int StepOrder(int state, bool inProduction, int ticksSinceOrder, int giveUpTicks, out bool fire)
		{
			fire = false;
			if (state == OrderIssued)
				return inProduction ? OrderInProduction : ticksSinceOrder > giveUpTicks ? OrderNone : OrderIssued;

			if (state != OrderInProduction || inProduction)
				return state == OrderInProduction ? OrderInProduction : OrderNone;

			fire = true;
			return OrderNone;
		}

		/// <summary>
		/// The slot period of the early plan (a perf budget, not a behaviour value): the early plan waits for the bot's own slot of this period, so two bots of one stagger
		/// family never run an early plan on the same tick (their slot phases differ while the family has at most this many seats). The wait is at most this many ticks less one.
		/// </summary>
		public const int EarlySlotTicks = 25;

		/// <summary>
		/// Review note N3 on the early plan: a fired watch is not planned at once but on the bot's next stagger slot. <paramref name="dueTick"/> is the pending slot tick
		/// (-1 = none) and the return value replaces it. A regular plan on this call uses the pending early plan up. A bot without a stagger phase plans on the firing tick.
		/// </summary>
		public static int StepEarlySlot(int dueTick, bool fired, bool regularPlan, int tick, bool phased, int phase, int period, out bool plan)
		{
			plan = false;
			if (regularPlan)
				return -1;

			if (fired)
				dueTick = phased && period > 1 ? tick + ((phase - tick % period) % period + period) % period : tick;

			if (dueTick < 0 || tick < dueTick)
				return dueTick;

			plan = true;
			return -1;
		}

		/// <summary>Review note N2: an order uses the admission only when it came through the crawl claim, by the same producer and for the same building.</summary>
		public static bool OrderFromClaim(bool sameOwner, bool sameItem) => sameOwner && sameItem;

		/// <summary>At the pick: a field whose corridor is contested now is not committed; the next candidate is.</summary>
		public static bool PickAdmits(in Inputs i) => Admits(i);
	}
}
