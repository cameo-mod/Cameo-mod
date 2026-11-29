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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TEAM-CLUSTER-01 slice team_pincer, wiring v1 (design notes 03/04/05). The two arms of the existing pincer stage before two ENTRANCE GATES of the
	// target's zone instead of two points on a fan around it. Only the two staging points change: the blob bars, the split, the sync and the push are the
	// TEAM-PINCER-01 machinery, untouched. The gates come through IBotGateEntrances (public terrain and the bot's own fog memory; the squad manager does not
	// know who keeps the tables). Anything missing (no provider, tables not ready, fewer than two usable entrances, no hidden staging cell) = the old fan.
	// Stated limits of v1: two prongs only; no stagger, shared go, rear raid or air timing; an entrance whose shortest route crosses the target's zone
	// is not used; one target zone. The row is off in code and classic: with it off no line below runs.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateTeamPincer;
		IBotGateEntrances gateEntrances;
		int gateEntrancesTick = -1;
		IBotLearnedKnobs pincerGateKnobs;
		bool pincerGateKnobsRead;
		readonly List<(int Travel, CPos Entrance)> pincerGateOrder = [];

		/// <summary>team_pincer: the arms of a pincer stage before entrance gates of the target. Needs the pincer switch as the row it refines.</summary>
		internal bool TeamPincerGateOn => TeamLeadPincerOn && Info.TeamPincerGateEnabled && !ablateTeamPincer.Off(Player, AblationIds.TeamPincer);

		// Looked up once per tick: the provider is a conditional trait and may be switched while the game runs.
		IBotGateEntrances GateEntrances
		{
			get
			{
				if (gateEntrancesTick != World.WorldTick)
				{
					gateEntrancesTick = World.WorldTick;
					gateEntrances = Player.PlayerActor.TraitsImplementing<IBotGateEntrances>().FirstEnabledTraitOrDefault();
				}

				return gateEntrances;
			}
		}

		// Asks for the routes from where the blob will stand, so that they are done (under the lane budget) when the pincer is decided.
		void TeamPincerGatePrefetch(WPos from, WPos target)
		{
			if (!TeamPincerGateOn)
				return;

			var gates = GateEntrances;
			if (gates == null || !gates.GatesReady)
				return;

			var map = World.Map;
			var start = map.CellContaining(from);
			foreach (var entrance in gates.EntrancesOf(map.CellContaining(target)))
				gates.TravelCells(start, entrance);
		}

		// Two staging cells before two entrances of the target: the nearest reachable entrance by gate travel, and one more whose travel is within the
		// learned slack of it. Each cell must be legal and reachable for the sample's locomotor (the callers' own checks), at least the stand-off from the
		// target, and the two must be apart. Order of trial: travel, then cell (X, Y): a total order. False = the caller plans the old fan.
		bool TeamPincerGateStaging(CPos home, WPos target, Func<CPos, bool> legal, Func<CPos, bool> reachable, int standOff, out WPos rally0, out WPos rally1,
			out string detail)
		{
			rally0 = rally1 = default;
			detail = null;
			if (!TeamPincerGateOn)
				return false;

			var gates = GateEntrances;
			if (gates == null || !gates.GatesReady)
				return false;

			var map = World.Map;
			var targetCell = map.CellContaining(target);
			pincerGateOrder.Clear();
			foreach (var entrance in gates.EntrancesOf(targetCell))
			{
				var travel = gates.TravelCells(home, entrance);
				if (travel != int.MaxValue)
					pincerGateOrder.Add((travel, entrance));
			}

			if (pincerGateOrder.Count < 2)
				return false;

			pincerGateOrder.Sort((a, b) =>
			{
				var c = a.Travel.CompareTo(b.Travel);
				if (c == 0)
					c = a.Entrance.X.CompareTo(b.Entrance.X);

				return c != 0 ? c : a.Entrance.Y.CompareTo(b.Entrance.Y);
			});

			if (!pincerGateKnobsRead)
			{
				pincerGateKnobsRead = true;
				pincerGateKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			var slack = RefineryLearn.Resolve(pincerGateKnobs, "team_cluster.gate_eta_slack", Info.TeamPincerGateSlackPermille, 10, 1000);
			var hops = RefineryLearn.Resolve(pincerGateKnobs, "team_cluster.stage_hops", Info.TeamPincerStageHops, 1, 3);
			var limit = (long)pincerGateOrder[0].Travel * (1000 + slack) / 1000;

			CPos? Stage(CPos entrance)
			{
				// The learned distance first; one zone farther back when no hidden cell is found there.
				for (var h = hops; h <= Math.Min(hops + 1, 3); h++)
				{
					var cell = gates.StagingCell(home, entrance, h);
					if (cell.HasValue && legal(cell.Value) && (cell.Value - targetCell).LengthSquared >= standOff * standOff && reachable(cell.Value))
						return cell;
				}

				return null;
			}

			var found = 0;
			var first = default((int Travel, CPos Entrance));
			foreach (var candidate in pincerGateOrder)
			{
				if (candidate.Travel > limit)
					break;

				var cell = Stage(candidate.Entrance);
				if (cell == null)
					continue;

				var at = map.CenterOfCell(cell.Value);
				if (found == 0)
				{
					rally0 = at;
					first = candidate;
					found = 1;
					continue;
				}

				if (!TeamLeadCA.PincerSeparated(rally0, at, Info.TeamLeadPincerMinSeparationCells))
					continue;

				rally1 = at;
				detail = "gates=" + first.Entrance + "/" + candidate.Entrance + " travel=" + first.Travel + "/" + candidate.Travel + " of=" + pincerGateOrder.Count;
				return true;
			}

			rally0 = default;
			return false;
		}
	}
}
