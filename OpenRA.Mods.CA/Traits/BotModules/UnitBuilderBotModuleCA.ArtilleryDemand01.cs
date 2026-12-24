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
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// ARTILLERY-DEMAND-01: siege units weigh more in the unit roll while the bot remembers enemy defences its army does not out-range.
	// The inputs are the fog memory of defences and the own army; no enemy state is read. The term only multiplies, it never gates.
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateArtilleryDemand;

		// Needs the own-asset census: the army is read from the shared index only.
		bool ArtilleryDemandOn => switchesActive && Info.ArtilleryDemand01
			&& !ablateArtilleryDemand.Off(player, AblationIds.ArtilleryDemand01) && CensusOn;

		IBotRememberedDefenceProvider[] artilleryProviders;
		readonly List<(Player Enemy, int Range, int Value)> artilleryDefences = new();
		readonly Dictionary<string, int> artilleryRanges = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> artilleryThreatRanges = new(StringComparer.Ordinal);
#if CAMEO_DEV_LOGGING
		readonly SortedSet<string> artilleryQualified = new(StringComparer.Ordinal);
		bool artilleryAsked;
#endif
		int artilleryRefreshTick = int.MinValue;
		int artilleryTerm = 100;
		int artilleryShortest;

		// The longest range of a weapon that hits one of the targets (the rules of the type, never a live state).
		static int ArtilleryRange(ActorInfo info, Dictionary<string, int> cache, BitSet<TargetableType>[] targets)
		{
			if (cache.TryGetValue(info.Name, out var range))
				return range;

			// Spawners that launch an attacker when the armament fires (missiles, carrier craft); a mob master's members carry their own guns.
			var spawners = info.TraitInfos<BaseSpawnerMasterInfo>().Where(s => s is not MobSpawnerMasterInfo).ToArray();
			var weapons = info.TraitInfos<ArmamentInfo>()
				.Where(a => a.WeaponInfo != null)
				.Select(a => new ArtilleryWeaponCA(a.WeaponInfo.Range.Length, a.WeaponInfo.ValidTargets, a.WeaponInfo.InvalidTargets,
					spawners.Any(s => s.ArmamentNames.Count == 0 || s.ArmamentNames.Contains(a.Name))
						|| a.WeaponInfo.Warheads.Any(w => ArtilleryDemandCA.FiresAnotherWeapon(w.GetType().Name)),
					a.WeaponInfo.Warheads.OfType<DamageWarhead>().Select(w => (w.Damage, w.ValidTargets, w.InvalidTargets)).ToArray()));

			cache[info.Name] = range = ArtilleryDemandCA.GroundRange(weapons, targets);
			return range;
		}

		static bool ArtilleryTagged(IBotUnitRoles roles, string name) =>
			roles != null && roles.ActorRoles.TryGetValue(name, out var tags) && tags.Contains(BotUnitRole.Artillery);

		// Beside the counter observation, at its interval.
		void ArtilleryDemandRefresh()
		{
			if (!ArtilleryDemandOn || !UnitRollOn)
			{
				artilleryTerm = 100;
				return;
			}

			var now = world.WorldTick;
			if (now - (long)artilleryRefreshTick < Info.AdaptiveObservationInterval)
				return;

			artilleryRefreshTick = now;
			artilleryProviders ??= player.PlayerActor.TraitsImplementing<IBotRememberedDefenceProvider>().ToArray();
			artilleryDefences.Clear();
			foreach (var provider in artilleryProviders)
				foreach (var seen in provider.RememberedDefences())
				{
					if (seen.Observed == null || seen.Value <= 0)
						continue;

					var range = ArtilleryRange(seen.Observed, artilleryThreatRanges, ArtilleryDemandCA.ArmyTargets);
					if (range > 0)
						artilleryDefences.Add((seen.Enemy, range, seen.Value));
				}

			// Nothing seen: exactly neutral, and the own army is not read.
			if (artilleryDefences.Count == 0)
			{
				artilleryTerm = 100;
				ArtilleryDemandRow(0, 0, 0, 0, 0);
				return;
			}

			var roles = unitRoles ??= player.PlayerActor.TraitsImplementing<IBotUnitRoles>().FirstEnabledTraitOrDefault();
			long owned = 0, escort = 0, rangeTimesValue = 0, ranged = 0;
			foreach (var a in OwnPositionable())
			{
				if (a.Owner != player || a.IsDead || !AdaptiveCounterProduction.IsMobileCombat(a.Info))
					continue;

				long value = a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				if (ArtilleryTagged(roles, a.Info.Name))
				{
					owned += value;
					continue;
				}

				escort += value;
				var range = ArtilleryRange(a.Info, artilleryRanges, ArtilleryDemandCA.StructureTargets);
				if (range > 0)
				{
					rangeTimesValue += value * range;
					ranged += value;
				}
			}

			foreach (var queue in AIUtils.FindEnabledQueues(player))
				foreach (var item in queue.AllQueued())
					if (world.Map.Rules.Actors.TryGetValue(item.Item, out var queued) && ArtilleryTagged(roles, queued.Name)
						&& AdaptiveCounterProduction.IsMobileCombat(queued))
						owned += queued.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

			var reach = ArtilleryDemandCA.Reach(rangeTimesValue, ranged);
			var main = player.PlayerActor.TraitsImplementing<IBotMainTargetProvider>().Select(p => p.MainTarget).FirstOrDefault(t => t != null);
			long mainSiege = 0, otherSiege = 0;
			var counted = 0;
			var shortest = int.MaxValue;
			foreach (var defence in artilleryDefences)
			{
				// A defence the army out-ranges is not a siege problem.
				if (defence.Range < reach)
					continue;

				counted++;
				shortest = Math.Min(shortest, defence.Range);
				if (defence.Enemy == main)
					mainSiege += defence.Value;
				else
					otherSiege += defence.Value;
			}

			var otherEnemies = world.Players.Count(p => p != main && !p.NonCombatant && player.RelationshipWith(p) == PlayerRelationship.Enemy);
			var siege = ArtilleryDemandCA.Siege(mainSiege, otherSiege, otherEnemies);
			var valuePermille = RefineryLearn.Resolve(rollKnobs, ArtilleryDemandCA.ValueKnob, ArtilleryDemandCA.PriorValuePermille,
				ArtilleryDemandCA.MinValuePermille, ArtilleryDemandCA.MaxValuePermille);
			var gain = RefineryLearn.Resolve(rollKnobs, ArtilleryDemandCA.GainKnob, ArtilleryDemandCA.PriorGainPct, 0, ArtilleryDemandCA.MaxGainPct);
			var target = ArtilleryDemandCA.Target(siege, valuePermille, escort);
			var learning = player.PlayerActor.TraitsImplementing<IBotMixLearning>().FirstEnabledTraitOrDefault();
			var matchup = learning != null && learning.TryRoleValues(BotUnitRole.Artillery, out var values) ? WaveMixCA.Matchup(values) : 1.0;

			artilleryShortest = shortest;
			artilleryTerm = ArtilleryDemandCA.Term(target, owned, gain, matchup);
			ArtilleryDemandRow(counted, siege, reach, target, owned);
		}

		// The roll's question for one candidate: 100 unless there is a demand and this type carries the tag and out-ranges a counted defence.
		int ArtilleryDemandPct(ActorInfo candidate, IBotUnitRoles roles)
		{
			if (artilleryTerm <= 100 || !ArtilleryDemandOn)
				return 100;

			var qualifies = ArtilleryTagged(roles, candidate.Name)
				&& ArtilleryRange(candidate, artilleryRanges, ArtilleryDemandCA.StructureTargets) > artilleryShortest;
			ArtilleryDemandSeen(candidate.Name, qualifies);
			return qualifies ? artilleryTerm : 100;
		}

		// What the rolls since the last row asked, kept only while the decision sink is on.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ArtilleryDemandSeen(string name, bool qualifies)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			artilleryAsked = true;
			if (qualifies)
				artilleryQualified.Add(name);
#endif
		}

		// One row per refresh. qualified and state=no_siege_unit speak for the rolls since the row before.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ArtilleryDemandRow(int counted, long siege, int reach, long target, long owned)
		{
#if CAMEO_DEV_LOGGING
			var asked = artilleryAsked;
			var qualified = string.Join("|", artilleryQualified);
			artilleryAsked = false;
			artilleryQualified.Clear();
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "artillery_demand")
				.Str("state", asked && qualified.Length == 0 ? "no_siege_unit" : artilleryTerm > 100 ? "demand" : target > 0 ? "met" : "none")
				.Int("defences", artilleryDefences.Count).Int("counted", counted).Long("siege_value", siege).Int("reach", reach)
				.Long("target", target).Long("owned", owned).Int("term", artilleryTerm).Str("qualified", qualified));
#endif
		}
	}
}
