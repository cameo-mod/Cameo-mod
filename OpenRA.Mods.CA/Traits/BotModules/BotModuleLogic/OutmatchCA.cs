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
	/// OUTMATCH-01 stage 1 (OUTMATCH_01_DESIGN 3be685a8, sections 2 and 3; FIX_PLAN_20261209B F2; row outmatch_01). Pure rules, no world access.
	/// The bot wants an army worth the enemy army it has SEEN, times what it expects unseen, times the tier's outmatch factor (Hard = 1.25).
	/// The shortfall (the deficit) does two things: it keeps cash for units before extra buildings (S9 extra defence, S10 fractions), and it makes
	/// the unit roll lean harder on the counter to the seen enemy army. Nothing is refused outright: a building only waits for more cash.
	/// </summary>
	public static class OutmatchCA
	{
		/// <summary>Learned: how hard a deficit pushes, per mille of the boost per unit of deficit / own army.</summary>
		public const string BoostKKnob = "om.boost_k_permille";
		public const int MinBoostK = 50, MaxBoostK = 1000;

		/// <summary>Learned: the expected enemy army as per mille of the seen one (the unseen part; the stand-in until the scout band feeds it).</summary>
		public const string ExpectKnob = "om.expect_permille";
		public const int MinExpect = 1000, MaxExpect = 1500;

		/// <summary>Learned: percent the counter strength of the unit roll grows by at the full boost.</summary>
		public const string CounterGainKnob = "om.counter_gain_pct";
		public const int MinCounterGain = 0, MaxCounterGain = 300;

		/// <summary>The most the boost can be, per mille (design constant).</summary>
		public const int BoostCap = 200;

		/// <summary>
		/// The outmatch factor of a tier, per mille: 1000 + 50 (r + 1) on the tier line, read from the tier's army share line (500 + 25 r), so 2 x share + 50.
		/// Hard (share 600) = 1250. 0 = no tier line written: the rule is then inert.
		/// </summary>
		public static int Permille(int armyShareTargetPermille) =>
			armyShareTargetPermille < 0 ? 0 : Math.Clamp(2 * armyShareTargetPermille + 50, 1000, 1600);

		/// <summary>The army value this seat wants: seen x expected x outmatch, split over the living seats of its team.</summary>
		public static long Target(long enemySeen, int expectPermille, int outmatchPermille, int teamSeats)
		{
			if (enemySeen <= 0 || outmatchPermille <= 0)
				return 0;

			return enemySeen * Math.Clamp(expectPermille, MinExpect, MaxExpect) / 1000 * outmatchPermille / 1000 / Math.Max(1, teamSeats);
		}

		public static long Deficit(long target, long ownArmy) => Math.Max(0, target - Math.Max(0, ownArmy));

		/// <summary>The boost, 0..BoostCap per mille: deficit x K / own army (design section 3).</summary>
		public static int Boost(long deficit, long ownArmy, int boostK)
		{
			if (deficit <= 0 || boostK <= 0)
				return 0;

			return (int)Math.Min(BoostCap, deficit * boostK / Math.Max(1, ownArmy));
		}

		/// <summary>The unit roll's counter strength with the boost: strength x (1 + gain x boost / cap). A strength of 0 (profile off or ablated) stays 0.</summary>
		public static int CounterStrength(int strength, int boost, int gainPct)
		{
			if (strength <= 0 || boost <= 0 || gainPct <= 0)
				return strength;

			return (int)Math.Min(int.MaxValue, strength + (long)strength * gainPct * Math.Min(boost, BoostCap) / (100L * BoostCap));
		}

		/// <summary>Cash kept for units on top of the building reserve: boost per mille of the deficit (at most a fifth of it).</summary>
		public static int ExtraReserve(long deficit, int boost) =>
			deficit <= 0 || boost <= 0 ? 0 : (int)Math.Min(int.MaxValue, deficit * Math.Min(boost, BoostCap) / 1000);

		/// <summary>The stages that wait for the extra reserve: extra defence and the fraction roll. Power, refineries, tech and production never do.</summary>
		public static bool Defers(BaseBuildStage stage) => stage == BaseBuildStage.S9ExtraDefence || stage == BaseBuildStage.S10Fractions;

		/// <summary>The building reserve of a stage with the extra part. An unset or zero extra, or another stage = the reserve as is.</summary>
		public static int StageReserve(BaseBuildStage stage, int reserve, int extra) =>
			extra > 0 && Defers(stage) ? (int)Math.Min(int.MaxValue, (long)Math.Max(0, reserve) + extra) : reserve;
	}
}
