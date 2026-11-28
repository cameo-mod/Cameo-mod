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
	/// REF-FIELD-02 (USER PRIORITY 11-24, refinery spam; AUDIT_BASE_01 BASE-01). Pure rules, no state:
	/// - the planner side (row rf_field_gate): a field takes at most <c>cap</c> refineries, so the total is at most fields in reach x cap;
	///   a field where an own refinery was lost is locked until a minimum lock has run AND no enemy has been seen there for the quiet time;
	/// - the economy rung (row rf_economy_gate): ref1, then the first vehicle factory, then ref2; a minimum interval between refineries;
	///   from the third refinery on, a pending first copy (tech chain, each building once) goes first, for at most the yield time. An EXPANSION yard with
	///   no refinery of its own skips all three (the expansion refinery is the very next item after a new yard deploys, DESIGNER 11-22). REF-YARD-01
	///   (RCA-R03, row ref_yard_fix on): the first (main) yard never skips them once the player has a refinery; it only keeps the very first refinery ahead of the opening.
	/// A player with no refinery is never gated (no economy otherwise).
	/// </summary>
	public static class RefineryFieldGateCA
	{
		public enum EconomyVerdict { Allow, WaitFactory, WaitInterval, YieldEssential }

		/// <summary>The field already holds <paramref name="cap"/> refineries (own standing + pending). A cap of 0 or less never binds.</summary>
		public static bool Capped(int fieldRefineries, int cap) => cap > 0 && fieldRefineries >= cap;

		/// <summary>
		/// A refinery lost at <paramref name="lossTick"/> (negative = none) locks its field for <paramref name="lockTicks"/>, and after that
		/// while an enemy was seen there within <paramref name="quietTicks"/> (<paramref name="threatTick"/> negative = never). A loss older
		/// than <paramref name="memoryTicks"/> is forgotten.
		/// </summary>
		public static bool Locked(int now, int lossTick, int threatTick, int lockTicks, int quietTicks, int memoryTicks)
		{
			if (lossTick < 0 || now - lossTick > memoryTicks)
				return false;

			if (now - lossTick < lockTicks)
				return true;

			return threatTick >= 0 && now - threatTick < quietTicks;
		}

		/// <summary>The planner's extra block on an anchor: only while the row is on and the player owns a refinery.</summary>
		public static bool Blocks(bool on, int ownRefineries, bool capped, bool locked) => on && ownRefineries > 0 && (capped || locked);

		/// <summary>
		/// REF-FIELD-02 c2 (CM FIX, Opus ruling): the war-factory wait never deadlocks. It ends when a vehicle factory type is no-space banned
		/// or used up its placement budget, or <paramref name="waitTicks"/> after the first refinery stood (<paramref name="firstStoodTick"/>
		/// negative = not yet). "No vehicle factory buildable" is the factoryBuildable input of <see cref="Economy"/>.
		/// </summary>
		public static bool FactoryWaitReleased(bool factoryBanned, bool placementFailed, int now, int firstStoodTick, int waitTicks) =>
			factoryBanned || placementFailed || (firstStoodTick >= 0 && now - firstStoodTick >= waitTicks);

		/// <summary>
		/// The economy rung's verdict for the next refinery. <paramref name="refineries"/> = owned + in production; <paramref name="yardWithoutRefinery"/> =
		/// an own construction yard has no own refinery near it; <paramref name="lastRefineryTick"/> = when the count last rose (negative = never);
		/// <paramref name="yieldSince"/> = when a pending first copy was first seen (negative = not yet); <paramref name="factoryWaitReleased"/> =
		/// <see cref="FactoryWaitReleased"/>.
		/// </summary>
		public static EconomyVerdict Economy(bool on, int refineries, bool yardWithoutRefinery, bool factoryBuildable, bool factoryOwnedOrQueued,
			bool factoryWaitReleased, int now, int lastRefineryTick, int minIntervalTicks, bool essentialPending, int yieldSince, int yieldTicks)
		{
			if (!on || refineries <= 0 || yardWithoutRefinery)
				return EconomyVerdict.Allow;

			if (factoryBuildable && !factoryOwnedOrQueued && !factoryWaitReleased)
				return EconomyVerdict.WaitFactory;

			if (lastRefineryTick >= 0 && now - lastRefineryTick < minIntervalTicks)
				return EconomyVerdict.WaitInterval;

			if (refineries >= 2 && essentialPending && (yieldSince < 0 || now - yieldSince < yieldTicks))
				return EconomyVerdict.YieldEssential;

			return EconomyVerdict.Allow;
		}

		/// <summary>
		/// REF-YARD-01 (RCA-R03): one own construction yard for the yard bypass. <paramref name="Id"/> is the actor id, <paramref name="Served"/> = an own refinery stands
		/// within the yard radius.
		/// </summary>
		public readonly record struct YardState(long Id, bool Served);

		/// <summary>
		/// REF-YARD-01: the main yard's actor id. <paramref name="known"/> (negative = none yet) is the id remembered from an earlier call and always wins, so the main yard stays
		/// the main yard after it is lost (a surviving expansion yard keeps its bypass); with none known the lowest id of the live yards is the first yard, the main base (-1 = no yard yet).
		/// </summary>
		public static long MainYardId(System.Collections.Generic.IReadOnlyList<YardState> yards, long known)
		{
			if (known >= 0)
				return known;

			var first = -1L;
			for (var i = 0; i < yards.Count; i++)
				if (first < 0 || yards[i].Id < first)
					first = yards[i].Id;

			return first;
		}

		/// <summary>The OLD rule (REF-FIELD-02, the row ref_yard_fix off): any live yard has no own refinery within the yard radius.</summary>
		public static bool AnyYardUnserved(System.Collections.Generic.IReadOnlyList<YardState> yards)
		{
			for (var i = 0; i < yards.Count; i++)
				if (!yards[i].Served)
					return true;

			return false;
		}

		/// <summary>
		/// REF-YARD-01 (row ref_yard_fix on): an expansion yard (any yard but the main yard <paramref name="mainYardId"/>) has no own refinery within the yard radius. This is the only
		/// yard the economy rung's bypass honours: a main yard whose first refineries landed on fields beyond the radius (the home field taken by allies, the zone cap, the claim order)
		/// would otherwise stay "without a refinery" for good and skip ref1, war factory, ref2, the interval and the first-copy yield for every refinery after it (R3: 8 before the war factory).
		/// </summary>
		public static bool ExpansionYardUnserved(System.Collections.Generic.IReadOnlyList<YardState> yards, long mainYardId)
		{
			for (var i = 0; i < yards.Count; i++)
				if (yards[i].Id != mainYardId && !yards[i].Served)
					return true;

			return false;
		}

		/// <summary>
		/// REF-YARD-01 (row on): pipeline stage S2 (above the opening) asks for a refinery while a yard has none: any unserved yard while no own refinery stands (the very first refinery
		/// goes first, as before), and once one stands only an expansion yard. The main yard's later refineries come from the opening (ref1, war factory, ref2) and S7.
		/// </summary>
		public static bool YardWantsFirstRefinery(System.Collections.Generic.IReadOnlyList<YardState> yards, long mainYardId, int standingRefineries) =>
			standingRefineries > 0 ? ExpansionYardUnserved(yards, mainYardId) : AnyYardUnserved(yards);
	}
}
