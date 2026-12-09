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
	// F4 OPENING-01 (design v2, Leader accepted 5c5ba5c0): the credit metric's first-combat tick. Log-only and opt-in: one "opening" decision row,
	// reason first_combat_unit, when the bot's first armed mobile unit is seen. Sampled every SampleTicks, and only while the decision log is on.
	// With the log off it writes no row and keeps no sample state; the decision hub reference is cached once. Observation only: no order, no pick, no cost and no RNG.
	public sealed class BaseBuilderOpeningFirstCombatLog
	{
		public const string Topic = "opening";
		public const string Reason = "first_combat_unit";
		public const int SampleTicks = 25;

		CameoLogHub hub;
		bool hubResolved;
		bool logged;
		int lastSample = int.MinValue / 2;

		// The decision hub is looked up on the first call only and kept. Note runs on every bot tick.
		public void Note(World world, Player player)
		{
			if (!hubResolved)
			{
				hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
				hubResolved = true;
			}

			if (logged || hub?.Decisions.Enabled != true)
				return;

			var tick = world.WorldTick;
			if (tick - lastSample < SampleTicks)
				return;

			lastSample = tick;
			var first = FirstArmedMobile(world, player);
			if (first == null)
				return;

			logged = true;
			hub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "base_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", Topic)
				.Str("reason", Reason)
				.Long("actor_id", first.ActorID)
				.Str("unit", first.Info.Name)
				.Int("cx", first.Location.X)
				.Int("cy", first.Location.Y));
		}

		// An own armed mobile unit: it has AttackBase, moves, and is neither a building nor a harvester. Read from the own actors only.
		// A pre-placed start unit that matches counts as first combat: the metric is the first armed unit seen, not the first shot fired.
		static Actor FirstArmedMobile(World world, Player player) =>
			world.ActorsHavingTrait<AttackBase>().FirstOrDefault(a => a.Owner == player && !a.IsDead && a.IsInWorld
				&& a.Info.HasTraitInfo<MobileInfo>() && !a.Info.HasTraitInfo<BuildingInfo>() && !a.Info.HasTraitInfo<HarvesterInfo>());
	}
}
