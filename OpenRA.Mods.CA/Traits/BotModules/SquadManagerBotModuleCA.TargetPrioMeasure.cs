#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// FOCUS-FIRE P0 part A (PLAYTEST_20261212_MICRO_01 section 5, USER rule focus fire = P0): measuring rows for the target-priority planner. Observation only:
	/// no decision reads any counter here, and every row goes through the decision sink, which exists only in a DEV build (DecisionLogOn is false otherwise).
	/// tp_plan and tp_assign are change-only, so they cannot say whether a squad is planned at all; tp_visit does: one row per squad per TpVisitPeriod ticks
	/// with the squad's state, its member count, how often the planner ran for it in the window and what it did with its shooters.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		// A logging budget, not a behaviour number: one row per squad per this many ticks (the state-dump cadence of the decision log).
		const int TpVisitPeriod = 250;

		int tpVisitFlushTick = -1;
		readonly HashSet<Actor> tpHadVolley = [];

		/// <summary>The planner ran for this squad (any state, any purpose): count what it did. Called by TargetPrioIssue right after the plan.</summary>
		internal void TpVisitNote(SquadCA owner, TargetPrioSquadState st, int memberCount)
		{
			if (!DecisionLogOn)
				return;

			st.WinVisits++;
			st.WinShooters += st.Shooters.Count;
			st.WinPlanned += st.Plan.Count;
			st.WinFree += Math.Max(0, st.Shooters.Count - st.Plan.Count);
			st.WinTargets += st.Targets.Count;
			st.WinReleased += st.Released.Count;
			st.WinNotInBlock += Math.Max(0, memberCount - st.Shooters.Count);
			if (st.Targets.Count == 0)
				st.WinNoTargetVisits++;
		}

		/// <summary>Free shooters of the finished plan that had no positive volley against any candidate of any group (no weapon model, wrong target class, out of the horizon).</summary>
		void TpVisitNoVolley(TargetPrioSquadState st, List<Actor> free)
		{
			if (!DecisionLogOn)
				return;

			foreach (var a in free)
				if (!tpHadVolley.Contains(a))
					st.WinNoVolley++;
		}

		/// <summary>Once per TpVisitPeriod ticks: one tp_visit row for every squad that has members, then the window counters restart.</summary>
		void TpVisitFlush()
		{
			if (!DecisionLogOn)
				return;

			var now = World.WorldTick;
			if (tpVisitFlushTick >= 0 && now - tpVisitFlushTick < TpVisitPeriod)
				return;

			tpVisitFlushTick = now;
			for (var i = 0; i < Squads.Count; i++)
			{
				var s = Squads[i];
				if (s.Units.Count == 0)
					continue;

				TpStates.TryGetValue(s, out var st);
				var state = s.FuzzyStateMachine?.CurrentState?.GetType().Name ?? "none";
				var line = BotDecisionLine.Begin("decision", now, ModuleId)
					.Int("seat", DecisionSeat)
					.Str("topic", "tp_visit")
					.Str("reason", state)
					.Int("squad", i)
					.Str("squad_type", s.Type.ToString())
					.Str("purpose", TargetPrioPurposes.Of(s.Type).ToString().ToLowerInvariant())
					.Int("units", s.Units.Count)
					.Bool("has_target", s.TargetActor != null)
					.Bool("tp_applies", TargetPrioFocusApplies(s))
					.Int("visits", st?.WinVisits ?? 0)
					.Int("shooters", st?.WinShooters ?? 0)
					.Int("planned", st?.WinPlanned ?? 0)
					.Int("free", st?.WinFree ?? 0)
					.Int("targets", st?.WinTargets ?? 0)
					.Int("no_target_visits", st?.WinNoTargetVisits ?? 0)
					.Int("free_no_volley", st?.WinNoVolley ?? 0)
					.Int("not_in_block", st?.WinNotInBlock ?? 0)
					.Int("released", st?.WinReleased ?? 0);
				decisionHub.Decisions.Commit(line);

				if (st != null)
				{
					st.WinVisits = st.WinShooters = st.WinPlanned = st.WinFree = st.WinTargets = 0;
					st.WinNoTargetVisits = st.WinNoVolley = st.WinNotInBlock = st.WinReleased = 0;
				}
			}
		}
	}
}
