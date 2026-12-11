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
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-FIX-E X1 (ablation row crawl_parity_team; PLAYTEST_20261209E_CRAWL_FIX_DESIGN_02 C2 with Fable N1/N2 of _03). The crawl's army-parity gate (e) compared the own army with the
	/// remembered army of EVERY enemy and counted no ally, so a 6v6 read 1 army against 6 and refused 64% of the crawl. With the row on, gate (e) reads the TEAM ratio: own plus allied combat units
	/// (mutual Ally, undecided, eligible, viewable) against exactly the same remembered enemy army (fog memory only). In a 1v1 there is no ally and it equals the old ratio. The old CombatRatioPct
	/// stays for its other readers. The floor is the learned knob crawl.parity_floor_pct, whose prior is the difficulty-scaled ArmyParityPct (resolved with the prior only until C3 adds the credit).
	/// Pure and world-free, for the tests.
	/// </summary>
	public static class CrawlParityTeam
	{
		public const string FloorKnob = "crawl.parity_floor_pct";
		public const int MinFloorPct = 20;
		public const int MaxFloorPct = 150;

		/// <summary>The row is written again after this many ticks when nothing else changed, and at once when the ratio moved by <see cref="RowRatioStep"/> or the verdict flipped.</summary>
		public const int RowRepeatTicks = 1500;
		public const int RowRatioStep = 10;

		/// <summary>The snapshot's team values: the ratio gate (e) reads and the credits the row shows. <see cref="Built"/> false = the row was off at the snapshot and the ratio is the legacy one.</summary>
		public readonly struct Parity
		{
			public readonly int RatioPct;
			public readonly long Own;
			public readonly long Ally;
			public readonly long Enemy;
			public readonly bool Built;

			public Parity(int ratioPct, long own, long ally, long enemy, bool built)
			{
				RatioPct = ratioPct;
				Own = own;
				Ally = ally;
				Enemy = enemy;
				Built = built;
			}

			public static Parity Legacy(int legacyRatioPct) => new(legacyRatioPct, 0, 0, 0, false);
		}

		/// <summary>N1: the team pass runs only while the row is on for this bot; off = no allied pass, no extra Predict, and the legacy ratio (gate (e) is master).</summary>
		public static Parity OrLegacy(bool rowOn, int legacyRatioPct, Func<Parity> build) =>
			rowOn ? build() : Parity.Legacy(legacyRatioPct);

		/// <summary>
		/// The ally rule shared with the stalemate allied sum (BotSituation.StalemateUrgency): another eligible player whose game is undecided and with whom the relationship is Ally both ways.
		/// </summary>
		public static bool CountsAsTeamAlly(bool isSelf, bool eligible, WinState winState, PlayerRelationship toAlly, PlayerRelationship fromAlly) =>
			!isSelf && eligible && winState == WinState.Undefined && toAlly == PlayerRelationship.Ally && fromAlly == PlayerRelationship.Ally;

		/// <summary>An allied actor joins the friendly side only when it is a combat unit and (for the crawl, fog-honest) this bot may view it.</summary>
		public static bool AlliedUnitCounts(bool combatUnit, bool viewable, bool viewableOnly) => combatUnit && (viewable || !viewableOnly);

		/// <summary>The square-law ratio x100 of own plus allied against the remembered enemy army; an empty enemy reads MaxRatio (passes), as the legacy ratio does.</summary>
		public static int TeamRatioPct(IReadOnlyList<(BotUnitProfile Unit, int Count)> friendly, IReadOnlyList<(BotUnitProfile Unit, int Count)> enemyArmy, bool useEffective) =>
			RatioPct(BotCombatPredictor.Predict(friendly, enemyArmy, useEffective));

		public static int RatioPct(BotCombatPredictor.Prediction p) => (int)Math.Round(p.Ratio * 100);

		/// <summary>The learned floor: a prior of 0 or less keeps the gate off (as ArmyParityAdmits does with floor 0); otherwise the prior is clamped to the knob bounds and read through the learned-knob seam.</summary>
		public static int Floor(IBotLearnedKnobs provider, int priorPct) =>
			priorPct <= 0 ? 0 : RefineryLearn.Resolve(provider, FloorKnob, Math.Clamp(priorPct, MinFloorPct, MaxFloorPct), MinFloorPct, MaxFloorPct);

		/// <summary>MIDDLE-01: gate (e) applies unless the exemption is on, a frontier is known and the own defence cover there reaches a positive minimum. Pure.</summary>
		public static bool GateApplies(bool coverExemptOn, bool hasFrontier, int coverValue, int coverMinValue) =>
			!(coverExemptOn && hasFrontier && coverMinValue > 0 && coverValue >= coverMinValue);

		/// <summary>The refusal reason of gate (e) with the row on.</summary>
		public static string RefusalText(int ratioPct, int floorPct) => $"army parity team {ratioPct}<{floorPct}";

		/// <summary>The row is due on the first evaluation, on a verdict change, on a ratio move of <see cref="RowRatioStep"/> or more, else every <see cref="RowRepeatTicks"/>.</summary>
		public static bool RowDue(int lastTick, bool lastVerdict, int lastRatioPct, bool verdict, int ratioPct, int tick) =>
			lastTick < 0 || verdict != lastVerdict || Math.Abs(ratioPct - lastRatioPct) >= RowRatioStep || tick - lastTick >= RowRepeatTicks;
	}
}
