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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Naval retreat and target selection use currently observed actors. Off preserves the legacy naval reads.")]
		public readonly bool FogNavyDefence = false;
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateFogNavyDefence;

		internal bool FogNavyDefenceOn => Info.FogNavyDefence && !ablateFogNavyDefence.Off(Player, AblationIds.FogNavyDefence);

		internal IEnumerable<Actor> VisibleNavyShipyards(Actor source)
		{
			var obs = ArmedTeamObservation(switchOn: true, needFogged: false);
			IEnumerable<Actor> candidates = obs == null ? World.ActorsHavingTrait<Building>() : TeamViewedEnemies(obs);
			foreach (var candidate in candidates)
				if (TeamVisibleSetRules.ServesEntry(candidate.IsInWorld, candidate.IsDead) && IsNotHiddenUnit(candidate)
					&& Info.NavalProductionTypes.Contains(candidate.Info.Name)
					&& candidate.AppearsHostileTo(source) && candidate.Info.HasTraitInfo<BuildingInfo>())
					yield return candidate;
		}

#if CAMEO_DEV_LOGGING
		int nextFogNavyLogTick;
		int fogNavyLogRows;
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void LogFogNavyPanic(int observed, int combatants, int damage, bool flee)
		{
#if CAMEO_DEV_LOGGING
			if (fogNavyLogRows >= 64 || World.WorldTick < nextFogNavyLogTick)
				return;

			var sink = World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink == null || !sink.Enabled)
				return;

			fogNavyLogRows++;
			nextFogNavyLogTick = World.WorldTick + 250;
			sink.Commit(BotDecisionLine.Begin("decision", World.WorldTick, "squad_navy")
				.Str("topic", AblationIds.FogNavyDefence).Str("source", "local")
				.Int("observed", observed).Int("combatants", combatants).Int("damage_states", damage)
				.Int("flee", flee ? 1 : 0));
#endif
		}
	}
}
