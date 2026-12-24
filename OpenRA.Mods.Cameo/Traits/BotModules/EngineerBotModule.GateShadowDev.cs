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
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModule
	{
		struct GateSample
		{
			public int Positive, Maximum, Approach;
			public long X250, X500, X1000, X2000, X4000;

			public void Add(int threat)
			{
				if (threat <= 0)
					return;

				Positive++;
				Maximum = Math.Max(Maximum, threat);
				var t = 1000L * threat;
				X250 += Math.Min(1000L, t / 250);
				X500 += Math.Min(1000L, t / 500);
				X1000 += Math.Min(1000L, t / 1000);
				X2000 += Math.Min(1000L, t / 2000);
				X4000 += Math.Min(1000L, t / 4000);
			}
		}

		void GateRow(Actor mover, Actor target, string site, string phase, string cause, int cells,
			int limit, bool pass, int exposed, GateSample data, bool measured, bool lethal)
		{
			var row = BotDecisionLine.Begin("decision", world.WorldTick, "engineer")
				.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "eng_gate_shadow")
				.Long("capturer_id", mover.ActorID).Long("target_id", target.ActorID)
				.Str("site", site).Str("phase", phase).Str("cause", cause)
				.Int("route_cells", cells).Int("approach_cells", data.Approach)
				.Int("old_exposed", exposed).Int("limit", limit).Bool("old_pass", pass).Bool("measured", measured);
			if (measured)
				row.Int("t_max", data.Maximum).Int("cells_t_pos", data.Positive)
					.Long("x_milli_250", data.X250).Long("x_milli_500", data.X500)
					.Long("x_milli_1000", data.X1000).Long("x_milli_2000", data.X2000)
					.Long("x_milli_4000", data.X4000).Bool("lethal", lethal)
					.Int("t_full", 1000).Bool("new_pass", !lethal && data.X1000 <= 1000L * limit);

			decisionHub.Decisions.Commit(row);
		}

		void ObserveRouteGate(Actor mover, Actor target, List<CPos> route, int exposed, int limit)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			// Danger is not regional value. Read the shared provider on the finished path only.
			var manager = sneakManager;
			if (manager == null || manager.IsTraitDisabled)
				manager = player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().FirstOrDefault(m => !m.IsTraitDisabled);

			var data = new GateSample();
			foreach (var cell in route)
			{
				if (InApproach(cell, target.Location, Info.ApproachCells))
					data.Approach++;
				else if (manager != null)
					data.Add(manager.EngineerSneakExposure(cell));
			}

			GateRow(mover, target, "gate", "capture", exposed > limit ? "exposed" : "pass",
				route.Count, limit, exposed <= limit, exposed, data, manager != null, false);
		}

		bool ObserveSneakGate(Actor mover, Actor target, IReadOnlyList<CPos> route, int from,
			CPos destination, int limit, Func<CPos, bool> lethal, string phase)
		{
			if (route == null)
			{
				if (decisionHub?.Decisions.Enabled == true)
					GateRow(mover, target, "sneak", phase, "no_route", 0, -1, false, -1, default, false, false);

				return false;
			}

			if (decisionHub?.Decisions.Enabled != true)
				return SneakRouteAccepts(route, from, destination, Info.ApproachCells, limit, sneakManager.EngineerSneakExposure, lethal);

			var data = new GateSample();
			var consumed = 0;
			var veto = false;
			int Threat(CPos cell)
			{
				var value = sneakManager.EngineerSneakExposure(cell);
				data.Add(value);
				consumed++;
				return value;
			}

			bool Lethal(CPos cell) => veto |= lethal(cell);

			var pass = SneakRouteAccepts(route, from, destination, Info.ApproachCells, limit, Threat, Lethal);
			var cause = route.Count == 0 ? "no_route" : pass ? "pass" : veto ? "lethal_end" : "exposed";
			// Complete only the unobserved suffix. The original predicate short-circuits on refusal.
			// The approach predicate is a memo over the existing local snapshot.
			for (var i = from + 1; i < route.Count; i++)
			{
				var cell = route[i];
				if (InApproach(cell, destination, Info.ApproachCells))
				{
					data.Approach++;
					if (!pass && !veto)
						veto = lethal(cell);
				}
				else if (consumed > 0)
					consumed--;
				else
					data.Add(sneakManager.EngineerSneakExposure(cell));
			}

			GateRow(mover, target, "sneak", phase, cause, Math.Max(0, route.Count - from - 1),
				limit, pass, data.Positive, data, route.Count > 0, veto);
			return pass;
		}
	}
}
#endif
