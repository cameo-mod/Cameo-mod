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
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
#endif

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// EARLY_PLAY_ROW_01 (DEV log only; AGGRESSION_VARIETY_01 section 5): the facts of one early play at its launch or at its end. PlayTick is the launch tick and
	/// joins the two rows of one run (with seat and play). A number that is not known is -1 and a cell that is not known is left out; TargetKilled is -1 unknown, 0 no, 1 yes.
	/// </summary>
	public readonly record struct EarlyPlayFacts(string Phase, string Play, int PlayTick, int Units, long Value, string LeadType, string TargetKind,
		CPos? From, CPos? Target, int TargetSeat, long EconKilled, long OwnLost, int TargetKilled, string EndReason);

	/// <summary>EARLY_PLAY_ROW_01: the row early_play as a decision line. Pure: no world access. It changes no decision; rows R116 and R117 and learned row 1 read it.</summary>
	public static class EarlyPlayRowCA
	{
		public const string Topic = "early_play";
		public const string Launch = "launch";
		public const string End = "end";

		public const string Sneak = "sneak_raid";
		public const string Harvester = "harvester_raid";
		public const string Rush = "infantry_rush";
		public const string Drop = "air_drop";

		/// <summary>Some of the launched value was left at the end. False when the loss is not known.</summary>
		public static bool LeftInTime(long value, long ownLost) => value > 0 && ownLost >= 0 && ownLost < value;

		/// <summary>The stage is written under "reason" and the end cause under "detail", as the sneak rows (topic ts) do.</summary>
		public static BotDecisionLine Line(int tick, string module, int seat, in EarlyPlayFacts f)
		{
			var line = BotDecisionLine.Begin("decision", tick, module).Int("seat", seat).Str("topic", Topic).Str("reason", f.Phase)
				.Str("play", f.Play).Int("play_tick", f.PlayTick).Int("units", f.Units).Long("value", f.Value)
				.Str("lead_type", f.LeadType ?? string.Empty).Str("target_kind", f.TargetKind ?? "unknown")
				.Int("target_seat", f.TargetSeat);
			if (f.From is { } from)
				line.Int("from_x", from.X).Int("from_y", from.Y);

			if (f.Target is { } t)
				line.Int("target_x", t.X).Int("target_y", t.Y);

			if (f.Phase == End)
				line.Long("econ_killed", f.EconKilled).Long("own_lost", f.OwnLost).Int("target_killed", f.TargetKilled)
					.Bool("left_in_time", LeftInTime(f.Value, f.OwnLost)).Str("detail", f.EndReason ?? string.Empty);

			return line;
		}
	}

#if CAMEO_DEV_LOGGING
	// EARLY_PLAY_ROW_01: the writers, one launch and one end per run of each play that exists today. DEV builds only. Nothing here is read by a decision.
	// What a run launched with (actors, value, target) is kept at the launch, because the plays change or clear their own fields before the end.
	// Not covered: guerrilla squads behind the raid launch gate (they have raid_gate rows and no end of their own), and raid on busy, which is a field of the sneak rows.
	public partial class SquadManagerBotModuleCA
	{
		readonly List<Actor> earlyRushActors = new();
		int earlyRushTick = -1;
		long earlyRushValue;
		readonly List<Actor> earlyDropActors = new();
		int earlyDropTick = -1;
		long earlyDropValue;
		CPos earlyDropTarget;

		internal void EarlyPlayRow(in EarlyPlayFacts facts)
		{
			if (DecisionLogOn)
				decisionHub.Decisions.Commit(EarlyPlayRowCA.Line(World.WorldTick, ModuleId, DecisionSeat, facts));
		}

		static int EarlyCost(Actor a) => a?.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

		static Actor EarlyLead(SquadCA squad)
		{
			foreach (var u in squad.Units)
				if (u.Actor.IsInWorld && !u.Actor.IsDead)
					return u.Actor;

			return null;
		}

		// The price of the kept actors that are dead, the number still alive and the first of those.
		static (long Lost, int Alive, Actor Lead) EarlyCount(List<Actor> kept)
		{
			long lost = 0;
			var alive = 0;
			Actor lead = null;
			foreach (var a in kept)
			{
				if (a.IsDead)
					lost += EarlyCost(a);
				else
				{
					alive++;
					lead ??= a;
				}
			}

			return (lost, alive, lead);
		}

		int EarlySeat(Player p) => p == null ? -1 : System.Array.IndexOf(World.Players, p);

		void EarlyRaidLaunch(SquadCA squad, Actor target, CPos cell, int value, int now)
		{
			var lead = EarlyLead(squad);
			EarlyPlayRow(new EarlyPlayFacts(EarlyPlayRowCA.Launch, EarlyPlayRowCA.Harvester, now, squad.Units.Count, value, lead?.Info.Name, "harvester",
				lead?.Location, cell, EarlySeat(target?.Owner), -1, -1, -1, null));
		}

		void EarlyRaidEnd(SquadCA squad, RaidRun run, string reason, int lost)
		{
			var lead = EarlyLead(squad);
			EarlyPlayRow(new EarlyPlayFacts(EarlyPlayRowCA.End, EarlyPlayRowCA.Harvester, run.StartTick, squad.Units.Count, run.StartValue, lead?.Info.Name, "harvester",
				lead?.Location, run.LastSeenCell, -1, -1, lost, run.KillObserved ? 1 : 0, reason));
		}

		void EarlyRushLaunch(SquadCA squad)
		{
			earlyRushActors.Clear();
			earlyRushValue = 0;
			foreach (var u in squad.Units)
				if (u.Actor.IsInWorld && !u.Actor.IsDead)
				{
					earlyRushActors.Add(u.Actor);
					earlyRushValue += EarlyCost(u.Actor);
				}

			earlyRushTick = World.WorldTick;
			var lead = earlyRushActors.Count > 0 ? earlyRushActors[0] : null;
			EarlyPlayRow(new EarlyPlayFacts(EarlyPlayRowCA.Launch, EarlyPlayRowCA.Rush, earlyRushTick, earlyRushActors.Count, earlyRushValue, lead?.Info.Name, "unknown",
				lead?.Location, null, -1, -1, -1, -1, null));
		}

		// Once per assignment pass after the launch: the run ends when every launched unit is dead (all_lost) or the squad is gone while some live (squad_gone).
		// The loss is the price of the launched units that are dead. What the rush killed is not tracked.
		void EarlyRushEnd()
		{
			if (earlyRushTick < 0)
				return;

			var (lost, alive, lead) = EarlyCount(earlyRushActors);
			var gone = infantryRushSquad == null || !infantryRushSquad.IsValid;
			if (alive > 0 && !gone)
				return;

			EarlyPlayRow(new EarlyPlayFacts(EarlyPlayRowCA.End, EarlyPlayRowCA.Rush, earlyRushTick, alive, earlyRushValue, lead?.Info.Name, "unknown",
				lead?.Location, null, -1, -1, lost, -1, alive == 0 ? "all_lost" : "squad_gone"));
			earlyRushTick = -1;
			earlyRushActors.Clear();
		}

		void EarlyDropLaunch(DropPermit plan, int now)
		{
			// A retry flight of the same mission is not a second launch.
			if (earlyDropTick >= 0 || dropCarrier == null)
				return;

			// The carrier first: the mission forgets it when it dies, and it is often the dearest part.
			earlyDropActors.Clear();
			earlyDropActors.Add(dropCarrier);
			earlyDropValue = EarlyCost(dropCarrier);
			foreach (var member in dropParty)
			{
				earlyDropActors.Add(member);
				earlyDropValue += EarlyCost(member);
			}

			earlyDropTick = now;
			earlyDropTarget = plan.Objective;
			EarlyPlayRow(new EarlyPlayFacts(EarlyPlayRowCA.Launch, EarlyPlayRowCA.Drop, now, dropParty.Count, earlyDropValue, dropCarrier.Info.Name, "unknown",
				dropCarrier.Location, earlyDropTarget, -1, -1, -1, -1, null));
		}

		// Called at the top of ReleaseDrop. units = the passengers still alive (the carrier is not counted as a unit, at the launch or here).
		void EarlyDropEnd()
		{
			if (earlyDropTick < 0)
				return;

			var (lost, alive, _) = EarlyCount(earlyDropActors);
			var carrier = earlyDropActors[0];
			if (!carrier.IsDead)
				alive--;

			EarlyPlayRow(new EarlyPlayFacts(EarlyPlayRowCA.End, EarlyPlayRowCA.Drop, earlyDropTick, alive, earlyDropValue, carrier.Info.Name, "unknown",
				carrier.IsDead ? null : carrier.Location, earlyDropTarget, -1, -1, lost, -1, dropAborted ? "aborted" : "released"));
			earlyDropTick = -1;
			earlyDropActors.Clear();
		}

		sealed partial class TankSneakPlay
		{
			int earlyTick = -1;
			long earlyValue;
			CPos earlyTarget;
			string earlyKind;

			// Called at the top of SendLeg, which both launch paths go through (own route and shared route) with the start value and the destination set.
			// The first leg of a run is its launch. The target, its kind and the value are kept: the way home changes the destination, and a hand-over lowers the start value.
			void EarlyLaunch(Actor leader)
			{
				if (earlyTick >= 0 || startValue == 0 || retreating)
					return;

				earlyTick = m.World.WorldTick;
				earlyValue = startValue;
				earlyTarget = destination;
				earlyKind = siteKind ?? "economy";
				m.EarlyPlayRow(new EarlyPlayFacts(EarlyPlayRowCA.Launch, EarlyPlayRowCA.Sneak, earlyTick, ids.Count, earlyValue, choice?.Name, earlyKind,
					leader?.Location, earlyTarget, -1, -1, -1, -1, null));
			}

			// Called from Report, which writes the end of every run. A run that never launched writes nothing.
			void EarlyEnd(string phase, string reason)
			{
				if (phase != "end" || earlyTick < 0)
					return;

				m.EarlyPlayRow(new EarlyPlayFacts(EarlyPlayRowCA.End, EarlyPlayRowCA.Sneak, earlyTick, ids.Count, earlyValue, choice?.Name, earlyKind,
					Leader()?.Location, earlyTarget, -1, payoff.EnemyEconDamage, payoff.OwnValueLost, -1, reason));
				earlyTick = -1;
			}
		}
	}
#endif
}
