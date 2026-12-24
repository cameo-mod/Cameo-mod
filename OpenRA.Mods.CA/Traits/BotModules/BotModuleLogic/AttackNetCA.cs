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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ATTACK-NET-PUBLISH-01 (USER 2026-12-23: first net fight or retreat; row attack_net_publish_01): the net-fight test of a team attack order.
	/// The blob's value is compared with the enemy army value of the bot's own estimate, times one learned margin. A fresh sighting decides both ways:
	/// a blob that beats the enemy goes without the unit bar (the value bar stays), a blob that does not is held. Without a fresh sighting the enemy is
	/// unknown, never zero: a blob the estimate calls too small waits once per episode for a bounded number of ticks, then the ordinary bars decide.
	/// Pure: no game-world access, no RNG, no static state.
	/// </summary>
	public static class AttackNetCA
	{
		/// <summary>The learned margin (tools/ai/learnables.yaml rank 631): own value needed per 1000 of enemy value.</summary>
		public const string Knob = "wave.net_margin_permille";

		public const int Prior = 1000;
		public const int Min = 700;
		public const int Max = 1600;

		/// <summary>Bars = the ordinary bars decide; Lift = the unit bar is dropped; Short = held, the seen enemy is stronger; Hold = held, the enemy is unknown.</summary>
		public enum Verdict { Bars, Lift, Short, Hold }

		/// <summary>The blob beats the enemy by the margin. An empty blob never does; an enemy value of 0 is beaten by any blob.</summary>
		public static bool Beats(long own, long enemy, int marginPermille) =>
			own > 0 && own * 1000 >= Math.Max(0, enemy) * Math.Clamp(marginPermille, Min, Max);

		/// <summary>ESTIMATE_FROM_TEAM_01: a total of 0 with no fresh sighting is an unknown enemy, not a beaten one. A fresh sighting makes a 0 a measured 0.</summary>
		public static bool Known(bool fresh, long enemy) => fresh || enemy > 0;

		/// <summary>ESTIMATE_FROM_TEAM_01: the leader's join in a team game does not pass on an armed estimate that knows nothing (the value-bar branch of JoinPasses). It waits for the
		/// episode hold like every held join (JoinReleased). A 1v1 has no release and is not changed; an estimate that is not armed keeps the plain bars.</summary>
		public static bool JoinKnown(bool passes, bool teamGame, bool estimate, bool fresh, long enemy) => passes && !(teamGame && estimate && !Known(fresh, enemy));

		/// <summary>The last sighting is recent enough. <paramref name="ageTicks"/> is int.MaxValue when the enemy army was never seen.</summary>
		public static bool Fresh(int ageTicks, int sincePass, int windowTicks) =>
			ageTicks != int.MaxValue && ageTicks >= 0 && (long)ageTicks + Math.Max(0, sincePass) <= Math.Max(1, windowTicks);

		/// <summary>The unknown-enemy hold may still run: not started yet (<paramref name="holdStart"/> below 0), or started less than the budget ago. A spent hold stays spent until the episode ends.</summary>
		public static bool HoldOpen(int now, int holdStart, int holdTicks) => holdStart < 0 || now - holdStart < Math.Max(0, holdTicks);

		/// <summary>
		/// The verdict for a publish or a promotion. <paramref name="bypass"/> = an all-in order (LATEPUSH); <paramref name="estimate"/> = an armed estimate exists.
		/// The unknown-enemy hold applies only when an order could go out now (<paramref name="barsReady"/>: the bars pass and the cadence allows a publish), so its budget is not spent on a blob that waits anyway.
		/// </summary>
		public static Verdict Judge(bool bypass, bool estimate, bool fresh, bool beats, bool barsReady, bool holdOpen)
		{
			if (bypass || !estimate)
				return Verdict.Bars;

			if (fresh)
				return beats ? Verdict.Lift : Verdict.Short;

			return !beats && barsReady && holdOpen ? Verdict.Hold : Verdict.Bars;
		}

		/// <summary>The ready answer after the verdict. A lifted blob still needs the join floor and the value bar; a held one is never ready.</summary>
		public static bool Ready(Verdict verdict, bool barsReady, int units, long value, int floorUnits, long valueBar) => verdict switch
		{
			Verdict.Lift => barsReady || (units >= Math.Max(1, floorUnits) && value >= Math.Max(0, valueBar)),
			Verdict.Short or Verdict.Hold => false,
			_ => barsReady,
		};

		/// <summary>
		/// The leader's group at the join gate (the team's idle blob): with a fresh sighting it must beat the enemy, without one it must carry the
		/// value bar. A rally order, an all-in order and a follower are not asked (<paramref name="bypass"/>).
		/// </summary>
		public static bool JoinPasses(bool bypass, bool estimate, bool fresh, bool beats, long value, long valueBar) =>
			bypass || !estimate || (fresh ? beats : value >= Math.Max(0, valueBar));

		/// <summary>The lift acts on the bar readers of its own order until that order has pushed (join, arrival bar, timeout). After the push later groups get the plain bars again.</summary>
		public static bool LiftApplies(bool netLift, bool pushed) => netLift && !pushed;

		/// <summary>A squad of the wave that left on a lift: formed no later than the push of that order. A group formed after the push is not.</summary>
		public static bool WaveSquad(bool netLift, bool pushed, int formedTick, int pushTick) => netLift && pushed && formedTick >= 0 && formedTick <= pushTick;

		/// <summary>A held leader join in a team game is released when the episode hold is spent, so a leader never stays home behind followers that went. A 1v1 has no followers and no release.</summary>
		public static bool JoinReleased(bool passes, bool teamGame, bool holdOpen) => passes || (teamGame && !holdOpen);

		/// <summary>The unit bar of an order that left on a lift: the join floor, never above the bar it replaces. A tier without a unit bar stays as it is.</summary>
		public static int LiftedUnits(int units, int floorUnits, bool lifted) => lifted ? Math.Min(units, Math.Max(1, floorUnits)) : units;

		/// <summary>The tl_publish reason of a held blob; null when the verdict holds nothing.</summary>
		public static string Why(Verdict verdict) => verdict == Verdict.Short ? "net_fight_short" : verdict == Verdict.Hold ? "net_unknown_hold" : null;
	}
}
