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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// DEFENCE-ON-SIGHT-01 (row defence_on_sight_01): what feeds the gate (DefenceSightGate). Fog-honest: only actors this player can see now are read.
	// It lives in the module and not in a queue manager, so every queue of the bot reads one answer.
	public partial class BaseBuilderBotModuleCA
	{
		readonly DefenceSightGate defenceSight = new();
		AblationLatch ablateDefenceOnSight;
		int defenceSightNextLook;

		// DEFENCE-ON-FIRST-SIGHT-01 (row defence_on_first_sight_01).
		AblationLatch ablateDefenceOnFirstSight;
		IBotFirstSightProvider[] firstSightProviders;
		bool defenceEnemySeen, defenceAwaitsSight;

		bool DefenceOnFirstSightArmed => Info.DefenceOnFirstSight && DefenceOnSightArmed && !ablateDefenceOnFirstSight.Off(player, AblationIds.DefenceOnFirstSight01);

		/// <summary>True while the gate is closed and no enemy has been seen: then every stage holds a ground defence, not only S4, S9 and S10.</summary>
		internal bool DefenceAwaitsFirstSight => DefenceSightClosed && defenceAwaitsSight;

		bool DefenceOnSightArmed => Info.DefenceOnSight && switchesActive && !ablateDefenceOnSight.Off(player, AblationIds.DefenceOnSight01);

		/// <summary>True while the row is on and nothing has opened the gate yet.</summary>
		internal bool DefenceSightClosed => defenceSight.IsClosed && DefenceOnSightArmed;

		/// <summary>For the DEV rows: what opened the gate, or "off" with the row off.</summary>
		internal string DefenceSightState => DefenceOnSightArmed ? defenceSight.Opened.ToString() : "off";

		// Once per LookTicks while the gate is closed (the first minutes only), then never again.
		void DefenceSightLook()
		{
			if (!defenceSight.IsClosed || world.WorldTick < defenceSightNextLook || !DefenceOnSightArmed)
				return;

			defenceSightNextLook = world.WorldTick + DefenceSightGate.LookTicks;

			// A bot without a refinery type can never place a second one, so nothing would open the gate for it.
			var seen = !DefenceOnFirstSightArmed || DefenceEnemySeen();
			defenceAwaitsSight = !seen;
			defenceSight.NoteRefineries(Info.RefineryTypes.Count == 0 ? 2 : AIUtils.CountActorByCommonName(RefineryBuildings), seen);
			if (defenceSight.IsClosed)
				DefenceSightScan();

			if (!defenceSight.IsClosed)
				DefenceSightOpened();
		}

		// Latches once true. A bot that cannot tell (no provider observes through fog) keeps the second-refinery rule, and from the exit tick on every bot does.
		bool DefenceEnemySeen()
		{
			if (defenceEnemySeen || world.WorldTick >= Info.DefenceFirstSightExitTicks)
				return defenceEnemySeen = true;

			firstSightProviders ??= player.PlayerActor.TraitsImplementing<IBotFirstSightProvider>().ToArray();
			var canTell = false;
			foreach (var provider in firstSightProviders)
			{
				if (!provider.TryGetEnemySeen(out var seen))
					continue;

				if (seen)
					return defenceEnemySeen = true;

				canTell = true;
			}

			return !canTell;
		}

		void DefenceSightScan()
		{
			var near = Info.DefenceNeedRadius;
			var watch = WDist.FromCells(DefenceSightGate.WatchCells(near));
			foreach (var yard in ConstructionYardBuildings.Actors)
			{
				if (yard.IsDead || !yard.IsInWorld || yard.Owner != player)
					continue;

				foreach (var a in world.FindActorsInCircle(yard.CenterPosition, watch))
				{
					if (a.IsDead || !a.IsInWorld || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy
						|| !a.Info.HasTraitInfo<AttackBaseInfo>() || !a.CanBeViewedByPlayer(player))
						continue;

					if (SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
						continue;

					defenceSight.NoteSeen(yard.ActorID, a.ActorID, DefenceSightCells(a, yard), near);
					if (!defenceSight.IsClosed)
						return;
				}
			}
		}

		static int DefenceSightCells(Actor a, Actor yard) => (a.CenterPosition - yard.CenterPosition).HorizontalLength / 1024;

		// Called for an own building an enemy hit. Without a standing yard every building counts as the base.
		void DefenceSightHit(Actor building)
		{
			if (!defenceSight.IsClosed || !DefenceOnSightArmed)
				return;

			var nearest = int.MaxValue;
			foreach (var yard in ConstructionYardBuildings.Actors)
				if (!yard.IsDead && yard.IsInWorld && yard.Owner == player)
					nearest = Math.Min(nearest, DefenceSightCells(building, yard));

			defenceSight.NoteHit(nearest == int.MaxValue ? 0 : nearest, Info.DefenceNeedRadius);
			if (!defenceSight.IsClosed)
				DefenceSightOpened();
		}

		// DEV row only: written once per game, when the gate opens. No decision reads it.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void DefenceSightOpened()
		{
#if CAMEO_DEV_LOGGING
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder")
				.Str("decision", "bb_defence_sight")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("opened", defenceSight.Opened.ToString())
				.Int("refineries", AIUtils.CountActorByCommonName(RefineryBuildings)));
#endif
		}
	}
}
