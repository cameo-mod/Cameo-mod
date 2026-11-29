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

		// Two staging cells before two entrances of the target: the nearest entrance by gate travel that HAS a usable staging cell, and one more whose
		// travel is within the learned slack of that one. A cell is usable when it is legal and reachable for the sample's locomotor (the callers' own
		// checks), at least the stand-off from the target and, for the second arm, apart from the first: all of it is tested inside the provider's
		// bounded search, so one refused cell does not lose the zone. Order of trial: travel, then cell (X, Y): a total order. False = the old fan.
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
			var found = false;
			var firstRally = default(WPos);
			bool Usable(CPos c) => legal(c) && (c - targetCell).LengthSquared >= standOff * standOff && reachable(c)
				&& (!found || TeamLeadCA.PincerSeparated(firstRally, map.CenterOfCell(c), Info.TeamLeadPincerMinSeparationCells));

			CPos? Stage(CPos entrance)
			{
				// The learned distance first; one zone farther back when no usable cell is found there.
				for (var h = hops; h <= Math.Min(hops + 1, 3); h++)
					if (gates.StagingCell(home, entrance, h, Usable) is { } cell)
						return cell;

				return null;
			}

			var first = default((int Travel, CPos Entrance));
			foreach (var candidate in pincerGateOrder)
			{
				// The slack is measured from the first entrance that can be USED: a nearer one without a staging cell does not narrow the choice.
				if (found && candidate.Travel > (long)first.Travel * (1000 + slack) / 1000)
					break;

				var cell = Stage(candidate.Entrance);
				if (cell == null)
					continue;

				var at = map.CenterOfCell(cell.Value);
				if (!found)
				{
					rally0 = firstRally = at;
					first = candidate;
					found = true;
					continue;
				}

				rally1 = at;
				detail = "gates=" + first.Entrance + "/" + candidate.Entrance + " travel=" + first.Travel + "/" + candidate.Travel + " of=" + pincerGateOrder.Count;
				return true;
			}

			rally0 = default;
			return false;
		}
	}
}
