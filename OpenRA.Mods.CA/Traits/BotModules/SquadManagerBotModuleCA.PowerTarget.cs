#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("A ground attack squad picks enemy power plants first while the enemy is seen to lean on defences that draw power. Acts only at a weight above 0.")]
		public readonly bool PowerTargets = false;

		[Desc("Weight of seen power-drawing defences against seen power plants (permille; prior of target.power_weight_permille). 0 = power plants are never picked first.")]
		public readonly int PowerTargetWeightPermille = 0;
	}

	// POWER-TARGET-01 (SMART-B4 second half, Orchestrator 12-22). Fog-honest: only buildings this player sees now, or remembers as frozen ghosts, are counted.
	// No type list: a power-drawing defence is an armed building whose Power trait draws, a power plant is a building whose Power trait gives.
	public partial class SquadManagerBotModuleCA
	{
		readonly Dictionary<string, (bool Defence, bool Generator, int Cost)> powerTargetKinds = new();
		IBotLearnedKnobs powerTargetKnobs;
		bool powerTargetKnobsLooked;
		AblationLatch ablatePowerTarget;
		int powerTargetTick = int.MinValue;
		bool powerTargetPreferred;

		// The enemy the verdict was counted for; null = all enemies (no main target).
		Player powerTargetEnemy;

		bool PowerTargetOn => Info.PowerTargets && !ablatePowerTarget.Off(Player, AblationIds.PowerTarget01);

		/// <summary>
		/// While the verdict holds, only the counted enemy's power plants among the candidates, or all candidates when there is none. Called after the risk gate,
		/// so the gate cannot empty the pick, and not by the radius pick: a squad never ignores the enemy in front of it. Never modifies the input.
		/// </summary>
		List<T> PowerTargetsOnly<T>(List<T> candidates, SquadCA owner, Func<T, ActorInfo> infoOf, Func<T, Player> ownerOf)
		{
			if (owner == null || candidates.Count < 2 || !PowerTargetOn || !PowerTargetCA.Applies(owner.Type) || !PowerTargetPreferred())
				return candidates;

			var enemy = powerTargetEnemy;
			return PowerTargetCA.PlantsOnly(candidates, c => (enemy == null || ownerOf(c) == enemy) && PowerTargetKind(infoOf(c)).Generator);
		}

		bool PowerTargetPreferred()
		{
			var now = World.WorldTick;
			if (powerTargetTick != int.MinValue && now - powerTargetTick < PowerTargetCA.RefreshTicks)
				return powerTargetPreferred;

			powerTargetTick = now;
			if (!powerTargetKnobsLooked)
			{
				powerTargetKnobsLooked = true;
				powerTargetKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			var weight = RefineryLearn.ResolveShifted(powerTargetKnobs, PowerTargetCA.WeightKnob, Info.PowerTargetWeightPermille,
				PowerTargetCA.Shift, PowerTargetCA.MinWeight, PowerTargetCA.MaxWeight);
			var defences = 0L;
			var generators = 0L;

			// Weight 0: no scan at all.
			if (weight > 0)
			{
				// One enemy in both halves: the main target when there is one.
				var enemy = powerTargetEnemy = EffectiveMainTarget();
				foreach (var seen in VisibleOfCandidates(EnemyCandidates(enemy)))
					if (enemy == null || seen.Owner == enemy)
						PowerTargetCount(seen.Info, ref defences, ref generators);

				var layer = Player.FrozenActorLayer;
				if (layer != null)
					foreach (var ghost in layer.FrozenActorsInRegion(World.Map.AllCells))
						if (ghost.IsValid && ghost.Visible && !ghost.Hidden && ghost.Owner != null
							&& (enemy == null ? Player.RelationshipWith(ghost.Owner) == PlayerRelationship.Enemy : ghost.Owner == enemy))
							PowerTargetCount(ghost.Info, ref defences, ref generators);
			}

			var preferred = PowerTargetCA.Prefer(defences, generators, weight);
			if (preferred != powerTargetPreferred)
				PowerTargetLog(preferred, weight, defences, generators);

			return powerTargetPreferred = preferred;
		}

		(bool Defence, bool Generator, int Cost) PowerTargetKind(ActorInfo info)
		{
			if (info == null)
				return default;

			if (!powerTargetKinds.TryGetValue(info.Name, out var kind))
			{
				var tags = TagsOf(info);
				var draws = false;
				foreach (var power in info.TraitInfos<PowerInfo>())
					draws |= power.Amount < 0;

				kind = (draws && tags != null && tags.Contains(BotTargetTags.Defence), tags != null && tags.Contains(BotTargetTags.Power),
					info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
				powerTargetKinds.Add(info.Name, kind);
			}

			return kind;
		}

		void PowerTargetCount(ActorInfo info, ref long defences, ref long generators)
		{
			var kind = PowerTargetKind(info);
			if (kind.Defence)
				defences += kind.Cost;

			if (kind.Generator)
				generators += kind.Cost;
		}

		// DEV row (topic power_target): written when the verdict changes.
		void PowerTargetLog(bool preferred, int weight, long defences, long generators)
		{
#if CAMEO_DEV_LOGGING
			if (!DecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat).Str("topic", "power_target").Str("decision", preferred ? "prefer_power" : "all_targets")
				.Int("weight_permille", weight).Long("powered_defence_value", defences).Long("generator_value", generators)
				.Str("enemy", powerTargetEnemy?.InternalName ?? "all"));
#endif
		}
	}
}
