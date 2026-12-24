#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// AA-FIRST-01 (row aa_first_01): the world wiring of AaFirstCA. A query only: no claim, no order, no random draw.
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateAaFirst;
		IBotLearnedKnobs aaFirstKnobs;
		bool aaFirstKnobsResolved;

		/// <summary>The anti-air types S9 offers first; empty when the row is off, no enemy aircraft were seen, or the own count has reached the learned need.</summary>
		string[] AaFirstNames(HashSet<string> buildableNames, bool pastHold = false)
		{
			if (!baseBuilder.AaFirstArmed || ablateAaFirst.Off(player, AblationIds.AaFirst01))
				return [];

			// A real sighting through fog only: DedicatedAntiAirAllowed also stays open with no intel provider, which is no sighting.
			var intel = player.PlayerActor.TraitsImplementing<IBotEnemyAirIntelProvider>().FirstEnabledTraitOrDefault();
			if (intel == null || !intel.TryGetEnemyAirIntel(out var observed) || !observed)
				return [];

			var buildable = baseBuilder.Info.BuildingFractions.Keys.Where(buildableNames.Contains).Select(AaFirstDefenceOf).Where(d => d.HitsAir).ToList();
			if (buildable.Count == 0)
				return [];

			var ownedDedicated = 0;
			var ownedHitsAir = 0;
			foreach (var kv in pipelineOwned.Concat(baseBuilder.BuildingsBeingProduced))
			{
				var defence = AaFirstDefenceOf(kv.Key);
				if (defence.HitsAir)
					ownedHitsAir += kv.Value;

				if (defence.Dedicated)
					ownedDedicated += kv.Value;
			}

			return AaFirstChoice(buildable, ownedDedicated, ownedHitsAir, pastHold);
		}

		internal bool ColonyAirOpen(string candidate)
		{
			if (!baseBuilder.AaFirstArmed || ablateAaFirst.Off(player, AblationIds.AaFirst01))
				return false;

			bool Dedicated(ActorInfo info) => CreepLinkCA.Colony(info)
				? CreepLinkCA.Weapon(info) == CreepLinkCA.Role.Air
				: IsArmedDefenceInfo(info) && BaseBuilderQueueEvalCA.IsDedicatedAntiAir(info);

			var count = world.Actors.Count(a => a.Owner == player && !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>() && Dedicated(a.Info));
			foreach (var pair in baseBuilder.BuildingsBeingProduced)
				if (world.Map.Rules.Actors.TryGetValue(pair.Key, out var info) && Dedicated(info))
					count += pair.Value;

			return AaFirstChoice([new AaFirstCA.Defence(candidate, true, true)], count, count, false).Length != 0;
		}

		string[] AaFirstChoice(List<AaFirstCA.Defence> buildable, int ownedDedicated, int ownedHitsAir, bool pastHold)
		{
			if (!aaFirstKnobsResolved)
			{
				aaFirstKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				aaFirstKnobsResolved = true;
			}

			var need = RefineryLearn.Resolve(aaFirstKnobs, AaFirstCA.NeedKnob, AaFirstCA.PriorNeed, AaFirstCA.MinNeed, AaFirstCA.MaxNeed);
			// AA-SEEN-AIR-01 (row aa_seen_air_01): the need grows with the enemy air value seen; unchanged when that row is off.
			return AaFirstCA.First(buildable, ownedDedicated, ownedHitsAir, AaSeenNeed(need, buildable, pastHold));
		}

		AaFirstCA.Defence AaFirstDefenceOf(string name) =>
			world.Map.Rules.Actors.TryGetValue(name, out var info) && IsArmedDefenceInfo(info)
				? new AaFirstCA.Defence(name, AaFirstCA.HitsAir(info), BaseBuilderQueueEvalCA.IsDedicatedAntiAir(info))
				: new AaFirstCA.Defence(name, false, false);
	}
}
