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
	/// CRAWL_FULL_COMMIT_DESIGN_02 slice S2, part a: the pure rules of D4 (goal hold) and D7 (one owner per goal in a team), with checklist 02 C7 and C8. USER 12-12: a committed goal is
	/// kept until it is reached or truly blocked; no target flip-flop. Nothing reads this class yet: the planner is wired to it behind the rows crawl_goal_hold and
	/// crawl_team_goal_claim in the next commits. Pure and world-free, integer ticks only, no random draw.
	/// </summary>
	public static class CrawlGoalHold
	{
		// ---- D4: why a committed goal ends. null = keep. ----

		public const string Reached = "reached";
		public const string TeamServed = "team_served";
		public const string ContestedParked = "contested_parked";
		public const string BlockedNoForward = "blocked_no_forward";
		public const string BlockedNoPath = "blocked_no_path";

		/// <summary>The park of a goal whose edge is in the claim reach while no link can be placed (in_reach_no_link). Not a block: the acceptance read counts it apart (review N2).</summary>
		public const string InReachParked = "in_reach_parked";
		public const string Unreachable = "unreachable";

		/// <summary>What the plan knows about the committed goal. Every member is a fact the planner already holds; none is hidden enemy state.</summary>
		public readonly struct Facts
		{
			/// <summary>The field is among the scored fields of this plan.</summary>
			public readonly bool Present;

			/// <summary>Why the scoring loop dropped it (a <see cref="CrawlLostCause"/> name), when it is not present.</summary>
			public readonly string LostCause;

			/// <summary>An own refinery can stand flush at the field (the G-REF-2 flush owner predicate). An ally's building that brings the field into reach does not make this true.</summary>
			public readonly bool OwnRefineryFlush;

			/// <summary>An ally's refinery already stands flush at the field.</summary>
			public readonly bool AllyRefineryFlush;

			/// <summary>The field can still be crawled to (not parked, not reserved by an MCV, inside the crawl cap).</summary>
			public readonly bool Crawlable;

			/// <summary>Every frontier variant is a proven no_forward_cell and the bounded timeout has passed.</summary>
			public readonly bool NoForwardProven;

			/// <summary>The route search found no path of buildable cells.</summary>
			public readonly bool NoBuildablePath;

			/// <summary>The contested-front pause has reached its bound (D5).</summary>
			public readonly bool ContestedPastBound;

			public Facts(bool present, string lostCause, bool ownRefineryFlush, bool allyRefineryFlush, bool crawlable, bool noForwardProven, bool noBuildablePath, bool contestedPastBound)
			{
				Present = present;
				LostCause = lostCause;
				OwnRefineryFlush = ownRefineryFlush;
				AllyRefineryFlush = allyRefineryFlush;
				Crawlable = crawlable;
				NoForwardProven = noForwardProven;
				NoBuildablePath = noBuildablePath;
				ContestedPastBound = contestedPastBound;
			}
		}

		/// <summary>
		/// The release reason of the committed goal, or null to keep it. There is no "beaten": no other field takes a committed goal, whatever its score. Order, first hit wins:
		/// reached (an own refinery can stand flush, or the loop dropped the field because an own refinery serves it); team_served (an ally's refinery stands flush there);
		/// a field that is gone (its lost cause, for example lost_depleted); blocked (no buildable path, then a proven no-forward-cell); contested past the pause bound; unreachable.
		/// An ally's claim alone never ends the goal here: whether that claim outranks mine is <see cref="AllyClaimEvicts"/>, asked before the field is scored.
		/// </summary>
		public static string Release(in Facts f)
		{
			if (f.OwnRefineryFlush || (!f.Present && f.LostCause == CrawlLostCause.ServedOwn))
				return Reached;

			if (f.AllyRefineryFlush)
				return TeamServed;

			if (!f.Present)
				return string.IsNullOrEmpty(f.LostCause) ? CrawlLostCause.NotScored : f.LostCause;

			if (f.NoBuildablePath)
				return BlockedNoPath;

			if (f.NoForwardProven)
				return BlockedNoForward;

			if (f.ContestedPastBound)
				return ContestedParked;

			return f.Crawlable ? null : Unreachable;
		}

		/// <summary>The reasons that count as success for the acceptance read (the field is served), as opposed to churn.</summary>
		public static bool IsServed(string reason) => reason == Reached || reason == TeamServed;

		// ---- D7: one owner per goal. ----

		/// <summary>The learned knob of the stale lapse and its bounds (design D7; prior 1500).</summary>
		public const string StaleKnob = "crawl.team_claim_stale_ticks";
		public const int StalePriorTicks = 1500;
		public const int MinStaleTicks = 750;
		public const int MaxStaleTicks = 3000;

		public static int ClampStaleTicks(int ticks) => Math.Clamp(ticks, MinStaleTicks, MaxStaleTicks);

		/// <summary>A goal claim as an ally publishes it. Sim state only, so every client reads the same values.</summary>
		public readonly struct Claim
		{
			public readonly int Field;
			public readonly int Seat;
			public readonly int CommitTick;

			/// <summary>The tick of the owner's last route progress toward the goal (a link that brought the frontier nearer or attached a later route cell). A contested pause does not refresh it.</summary>
			public readonly int LastProgressTick;

			/// <summary>C8: the owner reached the field and released the goal, and its refinery does not stand yet. -1 = not in that window; else the tick the window ends (the refinery-wait park).</summary>
			public readonly int ServedPendingUntil;

			/// <summary>Review N1 (R_CRAWL_S2CD): the OWNER's stale lapse at publish time, so every reader judges the lapse of this claim with the same value (a learned value can differ
			/// between allies of different factions). 0 = not given: the reader's own value is used.</summary>
			public readonly int StaleTicks;

			public Claim(int field, int seat, int commitTick, int lastProgressTick, int servedPendingUntil = -1, int staleTicks = 0)
			{
				Field = field;
				Seat = seat;
				CommitTick = commitTick;
				LastProgressTick = lastProgressTick;
				ServedPendingUntil = servedPendingUntil;
				StaleTicks = staleTicks;
			}
		}

		/// <summary>First commit wins; the same tick goes to the lower seat. True = (tickA, seatA) outranks (tickB, seatB).</summary>
		public static bool Outranks(int commitTickA, int seatA, int commitTickB, int seatB) =>
			commitTickA != commitTickB ? commitTickA < commitTickB : seatA < seatB;

		/// <summary>C8: the claim is in its served-pending window (reached, the refinery not standing yet, the wait not over).</summary>
		public static bool ServedPending(in Claim claim, int tick) => claim.ServedPendingUntil >= 0 && tick < claim.ServedPendingUntil;

		/// <summary>The claim has lapsed: no route progress for <paramref name="staleTicks"/>. A served-pending claim does not lapse before its window ends.</summary>
		public static bool Lapsed(in Claim claim, int tick, int staleTicks) =>
			!ServedPending(claim, tick) && (long)tick - claim.LastProgressTick >= StaleOf(claim, staleTicks);

		/// <summary>Review N1: the stale lapse a claim is judged with: the owner's published value when the claim carries one, else the reader's. Clamped either way.</summary>
		public static int StaleOf(in Claim claim, int readerStaleTicks) => ClampStaleTicks(claim.StaleTicks > 0 ? claim.StaleTicks : readerStaleTicks);

		/// <summary>An ally's claim that still holds its field: not lapsed, or served-pending.</summary>
		public static bool Holds(in Claim claim, int tick, int staleTicks) => !Lapsed(claim, tick, staleTicks);

		/// <summary>At MY PICK (I hold no goal on this field): an ally's claim that holds the field makes me skip it, whoever is older. A lapsed claim does not.</summary>
		public static bool AllyClaimBlocksPick(in Claim ally, int tick, int staleTicks) => Holds(ally, tick, staleTicks);

		/// <summary>
		/// C7, for MY COMMITTED goal: an ally's claim on the same field takes it from me only when the claim holds the field and outranks my commit. A claim made after my commit never
		/// evicts me (the first committer keeps the field); the same tick goes to the lower seat.
		/// </summary>
		public static bool AllyClaimEvicts(in Claim ally, int myCommitTick, int mySeat, int tick, int staleTicks) =>
			Holds(ally, tick, staleTicks) && Outranks(ally.CommitTick, ally.Seat, myCommitTick, mySeat);

		/// <summary>
		/// Review W1 (binding): a lapse is terminal for the claim's rank. My claim after route progress at <paramref name="tick"/>: when it had not lapsed, the same commit tick with the
		/// progress noted; when it HAD lapsed, a fresh claim committed at this tick. So progress after a lapse can never bring back the old, older commit tick and outrank an ally
		/// that took the field in between. A served-pending claim is returned unchanged (it is past its crawl).
		/// </summary>
		public static Claim AfterProgress(in Claim mine, int tick, int staleTicks)
		{
			if (mine.ServedPendingUntil >= 0)
				return mine;

			return Lapsed(mine, tick, staleTicks)
				? new Claim(mine.Field, mine.Seat, tick, tick, -1, mine.StaleTicks)
				: new Claim(mine.Field, mine.Seat, mine.CommitTick, tick, -1, mine.StaleTicks);
		}

		/// <summary>
		/// Review W1 (binding), for MY COMMITTED goal with my own claim in hand: an ally's claim that holds the field takes it from me when it outranks my commit, or when my own
		/// claim has lapsed (I stalled; the ally that took the field is its one owner). This is the form the planner must use; the reason to log is <see cref="TeamTaken"/>.
		/// </summary>
		public static bool AllyClaimEvicts(in Claim ally, in Claim mine, int tick, int staleTicks) =>
			Holds(ally, tick, staleTicks) && (Lapsed(mine, tick, staleTicks) || Outranks(ally.CommitTick, ally.Seat, mine.CommitTick, mine.Seat));

		/// <summary>The release reason when an ally's claim takes my committed goal (not a refinery standing: that is <see cref="TeamServed"/>).</summary>
		public const string TeamTaken = "team_taken";

		/// <summary>The DEV row on the taker's side is due when I commit a field whose previous owner's claim has lapsed.</summary>
		public static bool IsTakeAfterLapse(in Claim previous, int tick, int staleTicks) => Lapsed(previous, tick, staleTicks);
	}
}
