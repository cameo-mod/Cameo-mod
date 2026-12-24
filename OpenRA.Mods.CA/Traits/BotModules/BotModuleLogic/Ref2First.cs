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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// REF2-FIRST-01 (USER BINDING 11-26, Opus rulings): every player has at least 2 refineries early. The second refinery comes BEFORE the radar (the TECH personality
	/// is exempt from that half) and BEFORE the 2nd production building of each type (the RUSH personality is exempt from that half, so an early all-in stays possible).
	/// Order stays ref1, first war factory, ref2: the first copy of any production type is never held. Pure decisions, no state. The gate never cancels anything in flight;
	/// it only keeps a NEW radar or 2nd production start from being offered while ref2 is due.
	/// </summary>
	public static class Ref2First
	{
		public const int RefineryTarget = 2;
		public const string TechPersonality = "tech";
		public const string RushPersonality = "rush";

		/// <summary>
		/// ref2 is due: the switch is armed, the gate has not finished (ref2 reached or the bound ran out), fewer than <see cref="RefineryTarget"/> refineries stand or are in
		/// production, a refinery type is buildable and not at its max, and some reachable field still has room for one (the planner claims one with the cap lift).
		/// No reachable field under its cap = not due: the gate is skipped rather than holding the order for a refinery that cannot be placed.
		/// </summary>
		public static bool Due(bool armed, bool finished, int refineriesOwnedOrQueued, bool refineryBuildable, bool refineryMaxed, bool fieldUnderCap) =>
			armed && !finished && refineriesOwnedOrQueued < RefineryTarget && refineryBuildable && !refineryMaxed && fieldUnderCap;

		/// <summary>
		/// The planner's zone-cap lift: +1 while fewer than <see cref="RefineryTarget"/> refineries stand OR are in production. In production counts, matching the claim gate
		/// (claimable anchors must exceed the refineries in flight): with ref2 queued the lift drops, so no 3rd refinery is claimed before ref2 lands.
		/// </summary>
		public static bool LiftsCap(bool armed, int ownStanding, int inProduction) => armed && ownStanding + inProduction < RefineryTarget;

		/// <summary>The bound ran out: ref2 has been due for more than <paramref name="boundTicks"/> ticks (dueSince negative = never due).</summary>
		public static bool BoundExpired(int dueSince, int now, int boundTicks) => dueSince >= 0 && now - dueSince > boundTicks;

		/// <summary>
		/// Row ref2_stall_release: ref2 is startable now = it is due and the first-war-factory wait of the economy gate (ref1, war factory, THEN ref2) is not what holds the refinery: a vehicle
		/// factory type is not buildable at all, one is owned or in production, or the wait was released (<see cref="RefineryFieldGateCA.FactoryWaitReleased"/>). Mirrors the WaitFactory
		/// condition of <see cref="RefineryFieldGateCA.Economy"/>; the clock must not run while the order itself says wait for the war factory.
		/// </summary>
		public static bool Startable(bool due, bool factoryBuildable, bool factoryOwnedOrQueued, bool factoryWaitReleased) =>
			due && !(factoryBuildable && !factoryOwnedOrQueued && !factoryWaitReleased);

		/// <summary>Ticks between two stall-clock samples (the sample runs once per bot visit at most, and an evaluation only every this many ticks): the clock error stays under this against a 750-tick stall.</summary>
		public const int SampleTicks = 50;

		/// <summary>
		/// The stall-clock sample runs while the row is armed and the gate has not finished, from the start of the game (so the clock begins when ref2 really becomes startable, not when a radar or
		/// production pick first asks). A game in which ref2 was never due within the bound is left to the pick-time path (the sample stops; a later due re-enters it through <paramref name="dueSince"/>).
		/// </summary>
		public static bool SampleWindow(bool armed, bool finished, int dueSince, int now, int boundTicks) =>
			armed && !finished && (dueSince >= 0 || now < boundTicks);

		/// <summary>The startable clock: the tick ref2 became startable (kept while it stays startable), negative = not startable (consecutive startable ticks only; the outer bound never resets).</summary>
		public static int StartableSince(int since, bool startable, int now) => !startable ? -1 : since >= 0 ? since : now;

		/// <summary>
		/// Row ref2_stall_release: ref2 has been startable for more than <paramref name="stallTicks"/> ticks without a refinery starting (the count of owned plus queued stays under
		/// <see cref="RefineryTarget"/> while due), so the hold for it ends (the gate finishes and the old order runs). <paramref name="startableSince"/> negative = not startable.
		/// </summary>
		public static bool StallExpired(int startableSince, int now, int stallTicks) => startableSince >= 0 && now - startableSince > stallTicks;

		/// <summary>Row ref2_stand_clock: the verdict of one stall-clock sample. Only the counting verdict is credited; any other verdict pauses the count, which is kept and never reset.</summary>
		public const string CountingVerdict = "counting";

		/// <summary>
		/// Row ref2_stand_clock: what one stall-clock sample says. The count runs only when refinery 1 stands and ref2 can really start: due, no war-factory wait, and a building queue that can build the refinery is empty.
		/// The first reason that pauses the count is named, so the DEV verdict row says why.
		/// </summary>
		public static string StallCountVerdict(bool due, bool refineryStands, bool startable, bool queueFree) =>
			!due ? "not_due" : !refineryStands ? "no_refinery_standing" : !startable ? "war_factory_wait" : !queueFree ? "queue_busy" : CountingVerdict;

		/// <summary>
		/// Row ref2_stand_clock: ticks credited at a sample. The interval since the previous sample counts only when that sample was counting (start-of-interval rule); a paused interval adds nothing.
		/// </summary>
		public static int StallCountCredit(int counted, int lastTick, bool lastCounting, int now) =>
			lastTick >= 0 && lastCounting ? counted + (now - lastTick) : counted;

		/// <summary>Row ref2_stand_clock: more than <paramref name="stallTicks"/> counted ticks, the same strict test as the startable clock.</summary>
		public static bool CountedStallExpired(int counted, int stallTicks) => counted > stallTicks;

		/// <summary>Row ref2_before_radar: a radar provider is held while ref2 is due, except for the TECH personality.</summary>
		public static bool HoldsRadar(bool due, bool isRadarProvider, string personality) =>
			due && isRadarProvider && !IsPersonality(personality, TechPersonality);

		/// <summary>
		/// Row ref2_before_prod2: the 2nd or later production building of a role (barracks, vehicle factory, naval, air) is held while ref2 is due, except for the RUSH
		/// personality. The first copy of a role is never held.
		/// </summary>
		public static bool HoldsSecondProduction(bool due, bool isProduction, int roleOwnedOrQueued, string personality) =>
			due && isProduction && roleOwnedOrQueued >= 1 && !IsPersonality(personality, RushPersonality);

		/// <summary>ref2 outranks the refinery interval: a due ref2 passes the economy gate's interval wait (the first-war-factory wait is untouched).</summary>
		public static bool OutranksIntervalWait(bool due, int refineriesOwnedOrQueued) => due && refineriesOwnedOrQueued < RefineryTarget;

		static bool IsPersonality(string personality, string name) => string.Equals(personality, name, System.StringComparison.OrdinalIgnoreCase);
	}
}
