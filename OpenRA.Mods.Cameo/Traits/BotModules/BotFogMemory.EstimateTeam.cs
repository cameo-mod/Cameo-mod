#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// ESTIMATE_FROM_TEAM_01: while the team memory board serves an enemy, Observe returns before the own walk, so nothing fed the estimate (build 4: an enemy army of 0
	/// in 100 of 100 rows). Here the bot's own estimate core is fed from the team table instead: one read of the records the board already holds, no walk over the
	/// world, no classification, no frozen layer. The core is told exactly what the own walk tells it: a first sighting, a live sighting of a known unit, and a record
	/// that left the table (with "its cell was seen empty" from the pass that dropped it). What the team table holds is what the members see or remember, so the
	/// estimate stays fog-honest; a member's allies share their sight with it in the engine already.
	/// Each bot keeps its own core (its own kills, its own latent pool); <see cref="EstimateState.TeamHeld"/> is that core's "known to the table" while the board feeds it.
	/// </summary>
	internal sealed partial class BotFogMemory
	{
		readonly List<ObservedActor> estimateTeamDropped = new();
		Func<uint, bool> estimateTeamLive;
		Func<uint, bool> estimateTeamHolds;
		Func<uint, bool> estimateTeamGoneInView;
		Action<ObservedActor, bool, bool> estimateTeamSighted;
		Action<ObservedActor, bool> estimateTeamForgotten;
		EstimateState estimateTeamState;
		int estimateTeamOwner;
		int estimateTeamTick;

		// Called by ObserveByTeam for an enemy the board serves this tick (the pass of this world tick is complete). No-op while the estimate is off.
		void EstimateFromTeam(OpenRA.Player enemy, int tick)
		{
			var wasFed = estimates.TryGetValue(enemy, out var before) && before.TeamFed;
			if (EstimatePassBegin(enemy) is not EstimateState state)
				return;

#if CAMEO_DEV_LOGGING
			EstimatePartStart();
#endif
			var held = state.TeamHeld ??= new Dictionary<uint, ObservedActor>();
			if (!wasFed)
			{
				// The own walk fed the core until now: what the own table holds is what the core knows as placed.
				held.Clear();
				foreach (var pair in Table(enemy))
					held[pair.Key] = pair.Value;
			}

			// The delegates are made once per bot and read the three fields, so a pass allocates nothing.
			estimateTeamState = state;
			estimateTeamOwner = team.RawOwner(enemy);
			estimateTeamTick = tick;
			estimateTeamLive ??= id => team.SeenLive(estimateTeamOwner, id);
			estimateTeamHolds ??= id => team.Holds(estimateTeamOwner, id);
			estimateTeamGoneInView ??= id => team.ForgottenInView(id);
			estimateTeamSighted ??= (record, known, live) => EstimateSighted(estimateTeamState, record, known, live, estimateTeamTick);
			estimateTeamForgotten ??= (record, inView) => EstimateForgotten(estimateTeamState, record, inView);
			ReplayTeam(held, team.RememberedRaw(enemy), estimateTeamLive, estimateTeamHolds, estimateTeamGoneInView, estimateTeamDropped, estimateTeamSighted, estimateTeamForgotten);
			estimateTeamState = null;
			state.TeamFed = true;
#if CAMEO_DEV_LOGGING
			EstimatePartStop();
#endif
		}

		/// <summary>
		/// One replay of a team table against what a core holds as placed (<paramref name="held"/>, kept equal to the table on return). Per record one dictionary read:
		/// new to the core = a first sighting (live or remembered), held and seen live in the last pass = a live sighting, held and not live = nothing, as in the own walk.
		/// A held id the table dropped is reported once with the dropping pass's "cell in view"; the second loop runs only when an id is missing.
		/// </summary>
		internal static void ReplayTeam(Dictionary<uint, ObservedActor> held, IReadOnlyCollection<ObservedActor> records, Func<uint, bool> seenLive, Func<uint, bool> inTable,
			Func<uint, bool> goneInView, List<ObservedActor> dropped, Action<ObservedActor, bool, bool> sighted, Action<ObservedActor, bool> forgotten)
		{
			var before = held.Count;
			var kept = 0;
			foreach (var record in records)
			{
				var id = record.ActorID;
				var live = seenLive(id);
				if (held.TryGetValue(id, out var old))
				{
					kept++;
					if (live)
						sighted(record, true, true);

					if (!ReferenceEquals(old, record))
						held[id] = record;
				}
				else
				{
					sighted(record, false, live);
					held[id] = record;
				}
			}

			if (kept == before)
				return;

			dropped.Clear();
			foreach (var pair in held)
				if (!inTable(pair.Key))
					dropped.Add(pair.Value);

			foreach (var record in dropped)
			{
				forgotten(record, goneInView(record.ActorID));
				held.Remove(record.ActorID);
			}

			dropped.Clear();
		}

		/// <summary>The record a core holds as placed: the feed's copy while the team table feeds the core, the own table otherwise. Never both: an id only the unused source holds is not placed.</summary>
		internal static bool Placed(bool teamFed, Dictionary<uint, ObservedActor> teamHeld, Dictionary<uint, ObservedActor> own, uint id, out ObservedActor record)
		{
			record = null;
			var source = teamFed ? teamHeld : own;
			return source != null && source.TryGetValue(id, out record);
		}

		// Every reader of "what the core holds as placed" asks here: the located sum, the owner change, the kill note, the witnessed removal and the two note prunes.
		bool EstimatePlaced(OpenRA.Player enemy, EstimateState state, uint id, out ObservedActor record) =>
			Placed(state.TeamFed, state.TeamHeld, tables.TryGetValue(enemy, out var table) ? table : null, id, out record);

		// The prunes: an enemy without a state (never passed with the estimate on) is read from its own table as before.
		bool EstimateHolds(OpenRA.Player enemy, uint id) =>
			estimates.TryGetValue(enemy, out var state) ? EstimatePlaced(enemy, state, id, out _) : tables.TryGetValue(enemy, out var table) && table.ContainsKey(id);
	}
}
