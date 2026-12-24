#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// The pure decisions inside <see cref="GarrisonContestBotModule.TickContests"/>, free of World/Actor so every
	/// branch is unit-testable (AI_ARCHITECTURE hotspot #7). Behaviour is bit-identical to the inline conditions
	/// these replace — including the lease heartbeat inside the walker-done predicate, which is a side effect
	/// (renewal) embedded in a filter and must stay lazy, and the stand-down/timeout ordering.
	/// </summary>
	public static class GarrisonContestRules
	{
		/// <summary>A walking claim is superseded when an outranking ally claims the recorded cell — the claim
		/// set may be absent (flag off / 1v1) and the cell lookup may miss, so the cell read stays lazy.</summary>
		public static bool SupersedesClaim(bool hasClaimSet, bool hasCell, Func<bool> cellClaimed) =>
			hasClaimSet && hasCell && cellClaimed();

		/// <summary>A claim times out when its recorded start is older than the timeout — the start tick must exist
		/// before the subtraction, and the timeout only counts while a claim is not superseded.</summary>
		public static bool ClaimTimedOut(bool hasStartTick, int elapsedTicks, int timeoutTicks) =>
			hasStartTick && elapsedTicks > timeoutTicks;

		/// <summary>A walker leaves the claim when it is inside, dead, gone, stolen, or the lease no longer holds.
		/// The lease check is the heartbeat renewal — a side effect that must only run for a live walker still
		/// outside, so it arrives lazy.</summary>
		public static bool WalkerDone(bool inside, bool dead, bool inWorld, bool ownedByUs, Func<bool> leaseLost) =>
			WalkerDone(inside, dead, inWorld, ownedByUs, false, leaseLost);

		public static bool IdleGraceElapsed(long elapsedTicks, int graceTicks) => elapsedTicks >= graceTicks;

		/// <summary>After the strict order FIFO grace, an idle walker outside its house leaves without renewing its lease.</summary>
		public static bool WalkerDone(bool inside, bool dead, bool inWorld, bool ownedByUs, bool agedIdleOutside, Func<bool> leaseLost) =>
			inside || dead || !inWorld || !ownedByUs || agedIdleOutside || leaseLost();

		/// <summary>A neutral garrisonable may be contested when it is alive, neutral-owned, has room, is not already
		/// claimed by us, is not inside its block window, is not claimed by an outranking ally, has been scouted
		/// (fog-honest), and sits inside the frontier radius.</summary>
		public static bool IsContestable(bool alive, bool neutralOwned, bool hasSpace, bool alreadyClaimed,
			bool blocked, bool claimedByAlly, bool explored, bool withinRadius) =>
			alive && neutralOwned && hasSpace && !alreadyClaimed && !blocked && !claimedByAlly && explored && withinRadius;

		/// <summary>A spare idle infantry may walk when it can actually fight from a port and no other module owns it.</summary>
		public static bool IsContestWalker(bool alive, bool idle, bool canFight, bool claimedByOther) =>
			alive && idle && canFight && !claimedByOther;

		/// <summary>The claimed set's capacity gate — the pass stops once the claims, the lease pool, or the spare
		/// infantry run out.</summary>
		public static bool CapacityReached(int activeClaims, int maxClaims, int leasedWalkers, int maxLeased, int sparePool) =>
			activeClaims >= maxClaims || leasedWalkers >= maxLeased || sparePool <= 0;

		/// <summary>Occupied weight to aim for per claimed garrison, clamped to the building's own capacity.</summary>
		public static int DesiredWalkers(int garrisonMaxWeight, int desiredOccupancyWeight) =>
			Math.Min(garrisonMaxWeight, Math.Max(1, desiredOccupancyWeight));

		/// <summary>Contest ordering: nearest first, but distance is normalized by how much the building can hold —
		/// a big garrison justifies a longer walk. MaxWeight 0 sorts as weight 1, never divides by zero.</summary>
		public static long ContestRankKey(long distanceSquared, int garrisonMaxWeight) =>
			distanceSquared / Math.Max(1, garrisonMaxWeight);

		/// <summary>The claims cap on its own — the early-out when the claim book is already full.</summary>
		public static bool ClaimsFull(int activeClaims, int maxClaims) => activeClaims >= maxClaims;

		/// <summary>One more walker fits the claim when the occupancy target is unmet, the pool and the lease
		/// budget are not exhausted, and the garrison has room for the running total.</summary>
		public static bool FitsOneMore(int usedWeight, int desiredWeight, int poolCount, int leased, int maxLeased, bool hasSpace) =>
			usedWeight < desiredWeight && poolCount > 0 && leased < maxLeased && hasSpace;

		/// <summary>
		/// CIVIL-GARRISON-01 fog read: what the seat may know about a neutral garrisonable. Seen now = the live state. Not seen = only its last-known record (the frozen actor:
		/// it was neutral-owned when last seen; ChangeOwnerOnGarrisoner flips an occupied building to the garrisoner's owner, so a neutral-owned one is empty and holds
		/// its full capacity). No record = unknown: not contestable (a scout has to see it first). "Explored" is not "seen": the live owner, occupancy and survival of an
		/// unseen building are never read (the two-world fog test pins it).
		/// </summary>
		public static (bool Known, bool Alive, bool Neutral, bool HasSpace) ObserveGarrison(bool visible, bool liveAlive, bool liveNeutral, bool liveHasSpace,
			bool hasMemory, bool memoryNeutral, int maxWeight) =>
			visible ? (true, liveAlive, liveNeutral, liveHasSpace)
				: hasMemory ? (true, true, memoryNeutral, maxWeight > 0)
				: (false, false, false, false);

		/// <summary>How a contest claim ended, as far as the seat can KNOW. Unknown = the building was out of view and its last-known record shows no change: the walkers are gone but
		/// what happened to the building is hidden, so it is neither a loss nor a win.</summary>
		public enum ClaimOutcome { Done, TargetGone, ContestLost, LostUnits, Stuck, Superseded, Unknown }

		/// <summary>
		/// CIVIL-GARRISON fog fix (terminal): the outcome of a closed claim from own units and from observed state only. Own units decide Superseded, Stuck (own timer) and Done (a walker is
		/// inside, or we own the building). Beyond that the building is read live ONLY while its cell is in view (<paramref name="inView"/>): destroyed = TargetGone, enemy-owned =
		/// ContestLost, else LostUnits. Out of view it is read only through its last-known record (an enemy owner seen earlier = ContestLost); with no such record the outcome is
		/// Unknown, unless own walkers were lost on the way (LostUnits: their death is own-unit knowledge). The live readers arrive lazy so an unseen building's death or owner is never read (the two-world fog test passes readers that throw).
		/// </summary>
		public static ClaimOutcome ClaimTerminal(bool superseded, bool timedOut, bool anyInside, bool ownedByUs, bool walkersLost,
			bool inView, Func<bool> liveGone, Func<bool> liveEnemy, bool hasMemory, bool memoryEnemy)
		{
			if (superseded)
				return ClaimOutcome.Superseded;

			if (timedOut)
				return ClaimOutcome.Stuck;

			if (anyInside || ownedByUs)
				return ClaimOutcome.Done;

			if (inView)
				return liveGone() ? ClaimOutcome.TargetGone : liveEnemy() ? ClaimOutcome.ContestLost : ClaimOutcome.LostUnits;

			if (hasMemory && memoryEnemy)
				return ClaimOutcome.ContestLost;

			// Own walkers died (or left the world) out of view with nobody inside: the loss of OWN units is observed knowledge and is the same in every hidden world, so it still bleeds.
			return walkersLost ? ClaimOutcome.LostUnits : ClaimOutcome.Unknown;
		}

		/// <summary>Only an observed bleed (a loss, a wedge, a captured-by-enemy sighting) backs off the next contest; Unknown, Done, TargetGone and Superseded change no streak and no cooldown.</summary>
		public static bool BleedsContest(ClaimOutcome outcome) =>
			outcome == ClaimOutcome.LostUnits || outcome == ClaimOutcome.Stuck || outcome == ClaimOutcome.ContestLost;

		/// <summary>One more walker fits a REMEMBERED garrison (empty by the neutral-owner rule): the running weight plus the walker stays within the building's capacity.</summary>
		public static bool RememberedFits(int maxWeight, int usedWeight, int walkerWeight) => usedWeight + walkerWeight <= maxWeight;

		/// <summary>
		/// The explicit garrison-infantry demand: walkers wanted (the spare floor plus the walkers the best target takes) less the garrison-capable infantry that EXIST and stand idle,
		/// less the ones already requested or in production (those only reduce the ask, they never count as present), at most <paramref name="cap"/>. 0 = no ask.
		/// </summary>
		public static int GarrisonDemand(int spareFloor, int desiredWalkers, int readyCapable, int requestedOrInProduction, int cap) =>
			Math.Max(0, Math.Min(Math.Max(0, cap), Math.Max(0, spareFloor) + Math.Max(0, desiredWalkers) - Math.Max(0, readyCapable) - Math.Max(0, requestedOrInProduction)));
	}
}
