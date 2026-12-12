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
using OpenRA.Mods.Common.Traits;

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
		readonly List<uint> tpKillRetired = [];
		readonly HashSet<Actor> tpHadVolley = [];

		/// <summary>The planner ran for this squad (any state, any purpose): count what it did. Called by TargetPrioIssue right after the plan.</summary>
		internal void TpVisitNote(SquadCA owner, TargetPrioSquadState st, int memberCount)
		{
			if (!DecisionLogOn)
				return;

			TpKillSeen(st);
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

		// A logging budget, not a behaviour number: at most this many targets are tracked per squad (tp_kill) and this many rows are written per visit; the rest is counted in kill_dropped.
		const int TpKillTracked = 64;
		const int TpKillRowsPerVisit = 8;

		// A logging budget: a death is labelled only when the seat saw the target this recently (ticks); an older sighting is counted in kill_unseen, no row.
		const int TpKillSeenTicks = 50;

		/// <summary>An Attack order of this squad's plan went to <paramref name="target"/> (a target the seat sees now): remember the tick it was first ordered on and where it stood (read only by tp_kill).</summary>
		internal void TpFirstAssign(TargetPrioSquadState st, Actor target)
		{
			if (!DecisionLogOn || st.FirstAssign.ContainsKey(target.ActorID))
				return;

			if (st.FirstAssign.Count >= TpKillTracked)
			{
				st.WinKillDropped++;
				return;
			}

			st.FirstAssign[target.ActorID] = new TpKillRecord { Target = target, FirstTick = World.WorldTick, LastCell = target.Location, LastSeenTick = World.WorldTick };
		}

		/// <summary>One micro order of the attack state (kind 0 pull-back, 1 kite, 2 focus) and whether the action budget let it through.</summary>
		internal void TpMicroNote(SquadCA owner, int kind, bool granted)
		{
			if (!DecisionLogOn)
				return;

			// No state is created here: a squad the planner has not met yet loses this count, but logging on or off never changes what the planner sees.
			if (!TpStates.TryGetValue(owner, out var st))
				return;

			if (!granted)
				st.WinMicroRefused++;
			else if (kind == 0)
				st.WinMicroPull++;
			else if (kind == 1)
				st.WinMicroKite++;
			else
				st.WinMicroFocus++;
		}

		/// <summary>
		/// tp_kill, one pass over the ordered members plus one over the tracked targets (both bounded), before the planner prunes. A tracked target that is dead gets a row only when the
		/// seat saw it within TpKillSeenTicks AND sees the cell of that sighting now. The death itself is read from the actor's flag, so the row is an explicit DEV truth label
		/// (truth_label, seen_age_ticks) for the offline fit; no decision reads it. A target that left sight before it died is retired and counted in kill_unseen, no row.
		/// A tracked target nobody is ordered on any more (forgotten, unseen, re-planned) is retired, so a reacquired target starts a new record.
		/// </summary>
		void TpKillScan(SquadCA owner, TargetPrioSquadState st, TargetPrioPurpose purpose)
		{
			if (st.FirstAssign.Count == 0)
				return;

			foreach (var rec in st.FirstAssign.Values)
				rec.Shooters = 0;

			foreach (var kv in st.Ordered)
				if (st.FirstAssign.TryGetValue(kv.Value.ActorID, out var held) && held.Target == kv.Value)
					held.Shooters++;

			var rows = 0;
			var retired = tpKillRetired;
			retired.Clear();
			foreach (var kv in st.FirstAssign)
			{
				var rec = kv.Value;
				if (rec.Shooters == 0)
				{
					retired.Add(kv.Key);
					continue;
				}

				// Visibility first: a target out of sight is not asked whether it is dead (the record goes when nobody is ordered on it any more).
				if (!Player.Shroud.IsVisible(rec.LastCell) || !rec.Target.IsDead)
					continue;

				retired.Add(kv.Key);

				// The target left the seat's view before it died (it may have moved into fog while its old cell stays visible): no row.
				var seenAge = World.WorldTick - rec.LastSeenTick;
				if (seenAge > TpKillSeenTicks)
				{
					st.WinKillUnseen++;
					continue;
				}

				if (rows >= TpKillRowsPerVisit)
				{
					st.WinKillDropped++;
					continue;
				}

				rows++;
				var target = rec.Target;
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
					.Int("seat", DecisionSeat)
					.Str("topic", "tp_kill")
					.Str("reason", purpose.ToString().ToLowerInvariant())
					.Bool("truth_label", true)
					.Int("seen_age_ticks", seenAge)
					.Int("squad", Squads.IndexOf(owner))
					.Long("target", target.ActorID)
					.Str("target_type", target.Info.Name)
					.Int("target_value", target.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0)
					.Int("first_assign_tick", rec.FirstTick)
					.Int("ticks_to_kill", World.WorldTick - rec.FirstTick)
					.Int("shooters", rec.Shooters));
			}

			foreach (var id in retired)
				st.FirstAssign.Remove(id);
		}

		/// <summary>The cell of every tracked target the seat sees this visit (the planner's targets), so a later death can be checked against what the seat could see.</summary>
		void TpKillSeen(TargetPrioSquadState st)
		{
			if (st.FirstAssign.Count == 0)
				return;

			foreach (var t in st.Targets)
				if (st.FirstAssign.TryGetValue(t.ActorID, out var rec) && rec.Target == t)
				{
					rec.LastCell = t.Location;
					rec.LastSeenTick = World.WorldTick;
				}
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
					.Int("released", st?.WinReleased ?? 0)
					.Int("micro_pull", st?.WinMicroPull ?? 0)
					.Int("micro_kite", st?.WinMicroKite ?? 0)
					.Int("micro_focus", st?.WinMicroFocus ?? 0)
					.Int("micro_refused", st?.WinMicroRefused ?? 0)
					.Int("kill_dropped", st?.WinKillDropped ?? 0)
					.Int("kill_unseen", st?.WinKillUnseen ?? 0);
				decisionHub.Decisions.Commit(line);

				if (st != null)
				{
					st.WinVisits = st.WinShooters = st.WinPlanned = st.WinFree = st.WinTargets = 0;
					st.WinNoTargetVisits = st.WinNoVolley = st.WinNotInBlock = st.WinReleased = 0;
					st.WinMicroPull = st.WinMicroKite = st.WinMicroFocus = st.WinMicroRefused = st.WinKillDropped = st.WinKillUnseen = 0;
				}
			}
		}
	}
}
