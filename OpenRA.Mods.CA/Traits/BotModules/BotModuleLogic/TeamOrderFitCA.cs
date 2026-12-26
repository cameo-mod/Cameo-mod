#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TEAM-ORDER-FIT-01 (row team_order_fit_01): the rules of a team order that has its wave but may not go. Pure: no game-world access, no RNG, no static state.
	/// </summary>
	public static class TeamOrderFitCA
	{
		/// <summary>One enemy building the held order may aim at instead.</summary>
		public readonly record struct Offer(uint Id, WPos Pos, int Seat);

		/// <summary>The search of one order for a target its arrived blob beats: the offers of this round, the next one to test and the rounds that found nothing.</summary>
		public sealed class Track
		{
			public readonly List<Offer> Offers = new();
			public int At { get; private set; }
			public int Rounds { get; private set; }
			public bool ShrinkLogged;

			/// <summary>All offers of the round are tested (or there are none yet): the caller lists the known buildings again.</summary>
			public bool NeedsOffers => At >= Offers.Count;

			public Offer Next() => Offers[At++];

			/// <summary>Called at the end of a check that found no fit: the last offer was tested, so a whole round failed.</summary>
			public void EndCheck()
			{
				if (At < Offers.Count)
					return;

				Rounds++;
				Offers.Clear();
				At = 0;
			}

			/// <summary>The order fits its target: the search is over and a later hold starts a new one.</summary>
			public void Reset()
			{
				Offers.Clear();
				At = 0;
				Rounds = 0;
			}
		}

		/// <summary>
		/// The enemy army the net-fight test of a team order compares with: the army of the seat the team attacks plus the troops of the other enemy seats seen at the target
		/// (<paramref name="others"/>), at least what is observed there, and never above the sum of all enemy seats. With one enemy seat it is that sum. A seat estimate of 0
		/// (seat gone, or nothing known about it) keeps the sum, so an unknown seat is never an easy one.
		/// </summary>
		public static long SeatEnemy(long seat, long others, long observed, long total) =>
			seat > 0 ? Math.Min(Math.Max(seat + Math.Max(0, others), observed), Math.Max(0, total)) : total;

		/// <summary>
		/// The lift drops the unit bar, so it still needs a blob that beats all enemies together; a blob that beats only the attacked seat goes by the ordinary bars and is never
		/// smaller than the wave minimum. With one enemy seat (or the row off) both numbers are the same and nothing changes.
		/// </summary>
		public static AttackNetCA.Verdict LiftNeedsAll(AttackNetCA.Verdict verdict, bool beatsAll) =>
			verdict == AttackNetCA.Verdict.Lift && !beatsAll ? AttackNetCA.Verdict.Bars : verdict;

		/// <summary>The push is held and the arrived value has made no new best for <paramref name="stallTicks"/>: nobody else is coming.</summary>
		public static bool Stalled(int now, int holdSince, int progressTick, int stallTicks) =>
			holdSince >= 0 && progressTick >= 0 && (long)now - Math.Max(holdSince, progressTick) >= Math.Max(1, stallTicks);

		/// <summary>The unit bar of a held push: once nobody else is coming it is the wave minimum, no longer a share of the units still on the way. Never below the wave minimum.</summary>
		public static int NeedUnits(int needUnits, int waveMinUnits, bool stalled) => stalled ? Math.Min(needUnits, Math.Max(0, waveMinUnits)) : needUnits;

		/// <summary>No known target fits the blob (a whole round failed), nobody else is coming and the push-bar time is over: the order ends and its units are free.</summary>
		public static bool GivesUp(int now, int holdSince, int progressTick, int rounds, int maxTicks, int stallTicks) =>
			rounds > 0 && TeamLeadCA.PushBarDissolve(now, holdSince, maxTicks) && Stalled(now, holdSince, progressTick, stallTicks);

		/// <summary>
		/// At most two offers of one enemy seat: its outlying building (farthest from the middle of its known buildings, but no farther from the rally than that middle,
		/// so never behind the base) and the building nearest the rally. The outlying one comes first.
		/// </summary>
		public static void AddOffers(List<Offer> offers, int seat, IReadOnlyList<(uint Id, WPos Pos)> known, WPos rally)
		{
			if (known == null || known.Count == 0)
				return;

			long x = 0, y = 0;
			for (var i = 0; i < known.Count; i++)
			{
				x += known[i].Pos.X;
				y += known[i].Pos.Y;
			}

			var middle = new WPos((int)(x / known.Count), (int)(y / known.Count), 0);
			var reach = (middle - rally).HorizontalLengthSquared;
			var outer = -1;
			var near = -1;
			long outerFar = -1;
			var nearDist = long.MaxValue;
			for (var i = 0; i < known.Count; i++)
			{
				var toRally = (known[i].Pos - rally).HorizontalLengthSquared;
				if (toRally < nearDist)
				{
					nearDist = toRally;
					near = i;
				}

				var toMiddle = (known[i].Pos - middle).HorizontalLengthSquared;
				if (toRally <= reach && toMiddle > outerFar)
				{
					outerFar = toMiddle;
					outer = i;
				}
			}

			if (outer >= 0 && outer != near)
				offers.Add(new Offer(known[outer].Id, known[outer].Pos, seat));

			offers.Add(new Offer(known[near].Id, known[near].Pos, seat));
		}
	}
}
