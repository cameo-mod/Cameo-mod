#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	public interface IBotFlooredKnobs
	{
		int ResolveFloored(string knob, int prior, int min, int max, int floor, out int learned);
	}

	public static class DefendHitCA
	{
		public static int Used(int learned, int floor) => System.Math.Max(learned, floor);

		// Record only real damage. One additional pool response across all core assets per ProtectInterval.
		public sealed class Window
		{
			readonly (uint Id, long Until)[] hits = new (uint, long)[16];
			int next;
			long available;

			public bool TopUp(uint id, int now, int interval, bool covered, bool free)
			{
				var slot = -1;
				for (var i = 0; i < hits.Length; i++)
					if (hits[i].Id == id && hits[i].Until > now)
					{
						slot = i;
						break;
					}

				var repeat = slot >= 0;
				if (!repeat)
				{
					slot = next;
					next = (next + 1) % hits.Length;
				}

				var until = (long)now + System.Math.Max(1, interval);
				hits[slot] = (id, until);
				if (!repeat || !covered || !free || now < available)
					return false;

				available = until;
				return true;
			}
		}
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("SMART-R3 (row defend_enough_01): the size of a defence answer, ArbiterDefendMarginPercent, is one learned percent (defend.ratio_pct, 100-300).",
			"Default off = the fixed ArbiterDefendMarginPercent.")]
		public readonly bool DefendEnough = false;
	}

	// Row off = every answer is sized with the fixed ArbiterDefendMarginPercent, as in build 4.
	public static partial class AblationIds
	{
		public const string DefendEnough01 = "defend_enough_01";
	}

	// SMART-R3 (design SMART-R-SET-01): answer a raid with just enough. One percent for all users: the own answer (ArbiterProtectOwn), the share for an ally
	// (TeamDefendTick) and what the home guard keeps (GuardLend and its DEV row). A hidden attacker is answered by ArbiterBlindDraftUnits, which never reads it.
	public partial class SquadManagerBotModuleCA
	{
		public const string DefendRatioKnob = "defend.ratio_pct";
		public const int MinDefendRatio = 100;
		public const int MaxDefendRatio = 300;

		AblationLatch ablateDefendEnough;
		IBotLearnedKnobs defendEnoughKnobs;
		bool defendEnoughKnobsLooked;

		bool DefendEnoughOn => Info.DefendEnough && !ablateDefendEnough.Off(Player, AblationIds.DefendEnough01);

		bool defendBuildingHit;
		readonly DefendHitCA.Window defendHits = new();

		int DefendMargin() => DefendMargin(false, out _);

		int DefendMargin(bool ownBuildingHit, out int learned)
		{
			learned = -1;
			if (!DefendEnoughOn)
				return Info.ArbiterDefendMarginPercent;

			if (!defendEnoughKnobsLooked)
			{
				defendEnoughKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				defendEnoughKnobsLooked = true;
			}

			var prior = Info.ArbiterDefendMarginPercent;
			int margin;
			if (ownBuildingHit)
				margin = defendEnoughKnobs is IBotFlooredKnobs provider
					? provider.ResolveFloored(DefendRatioKnob, prior, MinDefendRatio, MaxDefendRatio, 150, out learned)
					: DefendHitCA.Used(prior, 150);
			else
				margin = learned = RefineryLearn.Resolve(defendEnoughKnobs, DefendRatioKnob, prior, MinDefendRatio, MaxDefendRatio);
#if CAMEO_DEV_LOGGING
			if (!ownBuildingHit) defendMarginRead = margin;
#endif
			return margin;
		}

#if CAMEO_DEV_LOGGING
		int defendEnoughRowTick = -100;
		int defendEnoughRows;
		int defendMarginRead = -1;

		// For log rows only. Asking the learned table counts as a decision read (training evidence), so a row never asks: it shows the percent of the last decision that did,
		// or the fixed percent while none has.
		int DefendMarginOfLastDecision() => DefendEnoughOn && defendMarginRead >= 0 ? defendMarginRead : Info.ArbiterDefendMarginPercent;
#endif

		// DEV only: one own answer with its size, at most one row per 100 ticks and seat. marginPct = the percent used, -1 when no ratio was needed.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void DefendEnoughRow(WPos at, DefendPriority priority, long attack, long defence, int learnedPct, int marginPct, long need, long got, int fromPool, int fromSquads)
		{
#if CAMEO_DEV_LOGGING
			var now = World.WorldTick;
			if (!DecisionLogOn || defendEnoughRows >= 600 || now - defendEnoughRowTick < 100)
				return;

			defendEnoughRowTick = now;
			defendEnoughRows++;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "defend_enough")
				.Int("learned", DefendEnoughOn ? 1 : 0)
				.Str("place", World.Map.CellContaining(at).ToString())
				.Str("priority", priority.ToString())
				.Int("blind", attack <= 0 ? 1 : 0)
				.Long("attack_seen", attack)
				.Long("defence_there", defence)
				.Int("learned_pct", learnedPct)
				.Int("margin_pct", marginPct)
				.Long("need", need)
				.Long("sent_value", got)
				.Int("from_pool", fromPool)
				.Int("from_squads", fromSquads));
#endif
		}
	}
}
