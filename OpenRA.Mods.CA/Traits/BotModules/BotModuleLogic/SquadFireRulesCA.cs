#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules
{
	// Pure policy seams. Callers must form candidates from own pathability and observed
	// threat only; no attacker actor is needed for an unknown-source retreat.
	public static class SquadFireRulesCA
	{
		public readonly struct Candidate
		{
			public readonly CPos Cell;
			public readonly bool Legal;
			public readonly int Threat;
			public readonly long HomeDistanceSquared;
			public readonly bool OutsideObservedRange;

			public Candidate(CPos cell, bool legal, int threat, long homeDistanceSquared, bool outsideObservedRange)
			{
				Cell = cell;
				Legal = legal;
				Threat = threat;
				HomeDistanceSquared = homeDistanceSquared;
				OutsideObservedRange = outsideObservedRange;
			}
		}

		public static T FirstValidOwner<T>(IEnumerable<T> ordered, Func<T, bool> valid, Func<T, bool> contains) where T : class
		{
			foreach (var entry in ordered)
				if (valid(entry) && contains(entry))
					return entry;

			return null;
		}

		public static bool RankBlocks(ArmyDuty claimant, bool core) =>
			claimant != ArmyDuty.FireResponse && (claimant == ArmyDuty.None || DutyArbiter.EffectiveRank(claimant, core) >= 4);

		public static bool CanVisitResponseUnit(bool firstOrder, bool idle) => firstOrder || idle;

		public static bool DecisionDue(int now, int hitTick) => hitTick >= 0 && now > hitTick;

		// Only an enemy's damage is a hit. The world actor (Tiberium and other terrain), own and allied splash are not.
		// Sight is no input: a shooter that is not revealed still counts.
		public static bool IsEnemyHit(PlayerRelationship? attacker) => attacker == PlayerRelationship.Enemy;

		// An unavailable threat estimate is not zero threat. Unknown sources always retreat.
		public static bool Engage(bool visible, bool threatKnown, int ownValue, int observedThreat, int learnedPercent) =>
			visible && threatKnown && ownValue > 0 && observedThreat >= 0 && learnedPercent > 0
				&& (long)ownValue * 100 >= (long)observedThreat * learnedPercent;

		// For a visible source, prefer getting outside its observed range; for unknown,
		// rank only legal cells by remembered threat then distance to an own/allied base.
		// The caller keeps trying if no legal cell exists; -1 is not an idle verdict.
		public static int SelectRetreat(IReadOnlyList<Candidate> candidates, bool visibleSource)
		{
			var best = -1;
			for (var i = 0; i < candidates.Count; i++)
			{
				var c = candidates[i];
				if (!c.Legal)
					continue;

				if (best < 0 || (visibleSource && c.OutsideObservedRange && !candidates[best].OutsideObservedRange)
					|| ((!visibleSource || c.OutsideObservedRange == candidates[best].OutsideObservedRange)
						&& (c.Threat < candidates[best].Threat || (c.Threat == candidates[best].Threat
							&& c.HomeDistanceSquared < candidates[best].HomeDistanceSquared))))
					best = i;
			}

			return best;
		}
	}
}
