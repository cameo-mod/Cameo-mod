#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// SPLASH-SPREAD-01 step 0 (DEV only, log only; nothing reads it): the rows splash_hit and splash_sum. Taken at the damage notice itself, because a queued notice
	// of a dead unit is dropped later. Buildings are left out: they cannot spread.
	public sealed partial class ModularBot
	{
		SplashHitTracker splashHits;
		SquadManagerBotModuleCA splashManager;

		void NoteSplashHit(Actor self, AttackInfo e)
		{
			if (decisionHub?.Decisions.Enabled != true || e.Damage == null || e.Damage.Value <= 0 || e.Attacker?.Owner == null || e.Attacker.Owner.NonCombatant
				|| self.Info.HasTraitInfo<BuildingInfo>() || player.RelationshipWith(e.Attacker.Owner) != PlayerRelationship.Enemy)
				return;

			if (splashManager == null || splashManager.IsTraitDisabled)
			{
				splashManager = null;
				foreach (var m in player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>())
					if (!m.IsTraitDisabled)
					{
						splashManager = m;
						break;
					}
			}

			var kind = SplashHitTracker.NoSquad;
			var squadUnits = 0;
			if (splashManager != null && splashManager.DevSquadOf(self, out var push, out var guard, out squadUnits))
				kind = push ? SplashHitTracker.Push : guard ? SplashHitTracker.Guard : SplashHitTracker.OtherSquad;

			var value = self.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var maxHp = self.TraitOrDefault<IHealth>()?.MaxHP ?? 0;
			var damage = maxHp > 0 ? 1000L * value * Math.Min(e.Damage.Value, maxHp) / maxHp : 0;
			splashHits ??= new SplashHitTracker(WriteSplashRow, WriteSplashSum);
			splashHits.Add(world.WorldTick, new SplashHitTracker.Hit(e.Attacker.ActorID, e.Attacker.Info.Name, self.ActorID, kind, squadUnits,
				self.Location.X, self.Location.Y, damage, e.DamageState == DamageState.Dead, value));
		}

		void WriteSplashRow(int tick, SplashHitTracker.GroupRow row)
		{
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "modular_bot")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", "splash_hit")
				.Int("hit_tick", row.HitTick)
				.Str("attacker", row.AttackerType)
				.Long("attacker_id", row.Attacker)
				.Str("where", SplashHitTracker.KindName(row.Kind))
				.Int("victims", row.Victims)
				.Int("squad_units", row.SquadUnits)
				.Int("span_cells", row.SpanCells)
				.Long("damage", row.Damage / 1000)
				.Int("deaths", row.Deaths)
				.Long("lost", row.Lost));
		}

		void WriteSplashSum(int tick, int kind, SplashHitTracker.Total total)
		{
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "modular_bot")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", "splash_sum")
				.Str("where", SplashHitTracker.KindName(kind))
				.Int("groups", total.Groups)
				.Int("multi_groups", total.MultiGroups)
				.Long("damage", total.Damage / 1000)
				.Long("multi_damage", total.MultiDamage / 1000)
				.Int("deaths", total.Deaths)
				.Int("multi_deaths", total.MultiDeaths)
				.Long("lost", total.Lost)
				.Long("multi_lost", total.MultiLost));
		}
	}
}
#endif
