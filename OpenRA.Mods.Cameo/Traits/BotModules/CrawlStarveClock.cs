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
	/// CRAWL FULL COMMIT S2-d (audit triage item 14, review R_CRAWL_S2B N4): the own-stall account of the committed crawl goal.
	/// <list type="bullet">
	/// <item>A plan whose wanted link OUR OWN QUEUE refused used to restart the stall clock, plan after plan, with no end. With crawl_goal_hold on no challenger ends the goal either, so a
	/// repeated refusal would hold it for the rest of the game. Here such a plan FREEZES the clock for the held ticks only, charged to a budget per goal (the caller passes the pause bound,
	/// CrawlMaxPauseTicks()). Once the budget is used the clock runs: a repeated own-queue refusal is starvation, not progress, and ends in the logged stall park.</item>
	/// <item>Only frontier progress (<see cref="OnProgress"/>) or another goal gives the budget back. An accepted claim does not: accept/refuse turns with no progress still run out.</item>
	/// <item>The ticks held by the bot's own work with no link wanted (a refinery first, a field in reach, the start gate) are only counted (<see cref="OwnWorkHeld"/>), for the DEV read.</item>
	/// </list>
	/// Pure and world-free, for the tests. Integer ticks only.
	/// </summary>
	public sealed class CrawlStarveClock
	{
		/// <summary>The release reason of a stall park that came after the own-queue budget was used.</summary>
		public const string StarvedParked = "own_queue_starved_parked";

		/// <summary>The committed goal the account is keyed on (-1 = none).</summary>
		public int Goal { get; private set; } = -1;

		/// <summary>The held ticks charged to <see cref="Goal"/> for own-queue refusals since its last progress.</summary>
		public int Used { get; private set; }

		/// <summary>The ticks the stall clock of <see cref="Goal"/> was restarted for the bot's own work with no link wanted (never bounded here; DEV read only).</summary>
		public int OwnWorkHeld { get; private set; }

		// The tick up to which the current run of held plans has been counted (-1 = the last plan was not held).
		int chargedTo = -1;
		int ownWorkTo = -1;

		void Key(int goal)
		{
			if (goal == Goal)
				return;

			Goal = goal;
			Used = 0;
			OwnWorkHeld = 0;
			chargedTo = -1;
			ownWorkTo = -1;
		}

		/// <summary>
		/// One plan whose wanted link our own queue refused. The ticks since the previous refused plan, within the remaining budget, are charged, and the stall clock's no-progress start moves by
		/// them (never past <paramref name="tick"/>). The first refused plan of a run charges nothing. Returns the new no-progress start.
		/// </summary>
		public int Freeze(int goal, int progressTick, int tick, int budgetTicks)
		{
			Key(goal);
			ownWorkTo = -1;
			if (goal < 0)
				return progressTick;

			if (chargedTo < 0)
			{
				chargedTo = tick;
				return progressTick;
			}

			var held = Math.Clamp(tick - chargedTo, 0, Math.Max(0, budgetTicks - Used));
			Used += held;
			chargedTo = tick;
			return Math.Min(tick, progressTick + held);
		}

		/// <summary>One plan whose stall clock was restarted for the bot's own work with no link wanted: counted, not bounded.</summary>
		public void NoteOwnWork(int goal, int tick)
		{
			Key(goal);
			chargedTo = -1;
			if (goal < 0)
				return;

			if (ownWorkTo >= 0)
				OwnWorkHeld += Math.Max(0, tick - ownWorkTo);

			ownWorkTo = tick;
		}

		/// <summary>A plan that held nothing (the clock runs): the next held plan starts a new run.</summary>
		public void NotHeld()
		{
			chargedTo = -1;
			ownWorkTo = -1;
		}

		/// <summary>The crawl made frontier progress: the goal's budget is whole again.</summary>
		public void OnProgress()
		{
			Used = 0;
		}

		/// <summary>Whether the own-queue budget of <paramref name="goal"/> is used up (a stall park after this is starvation).</summary>
		public bool Starved(int goal, int budgetTicks) => goal >= 0 && goal == Goal && budgetTicks > 0 && Used >= budgetTicks;
	}
}
