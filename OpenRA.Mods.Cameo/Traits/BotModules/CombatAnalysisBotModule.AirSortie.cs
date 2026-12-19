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
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class CombatAnalysisBotModule : IAirSortieObserver, INotifyDamage, IBotDecisionFinalRows
	{
		sealed class Serial
		{
			public int Number;
		}

		sealed class Flight
		{
			public readonly AirSortieEvidence Evidence = new();
			public Actor Plane;
			public Actor Objective;
			public object PriorActivity;
			public int Sequence;
			public int Intent;
			public int Departed = -1;
			public int Requested = -1;
			public int Loss = -1;
			public int ServiceTick = -1;
			public long Decision;
			public long Taken;
			public long FriendlyTaken;
			public long UnclassifiedTaken;
			public long VisibleNominal;
			public long FogNominal;
			public int VisibleHits;
			public int FogHits;
			public int Unlinked;
			public int FirstHit = -1;
			public int Value;
			public int Maximum;
		}

		readonly Dictionary<Actor, Flight> flights = new();
		readonly ConditionalWeakTable<Actor, Serial> serials = new();
		readonly List<Actor> closed = new();
		IBotDecisionSink sortieSink;
		long decisionSequence;
		long lastStrike;
		long strikeDecisions;
		long suppressedRevisions;
		long unattributed;
		int sortieSeat;

		bool IAirSortieObserver.Observing
		{
			get
			{
				if (IsTraitDisabled)
					return false;

				sortieSink ??= world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
				return sortieSink?.Enabled == true;
			}
		}

		long IAirSortieObserver.Decision()
		{
			sortieSeat = Array.IndexOf(world.Players, self);
			return ++decisionSequence;
		}

		BotDecisionLine FlightRow(Flight f, string topic)
		{
			return BotDecisionLine.Begin("decision", world.WorldTick, "air_sortie")
				.Sortie(topic).Int("seat", sortieSeat).Long("aircraft", f.Plane.ActorID)
				.Int("flight", f.Sequence).Long("decision_seq", f.Decision).Int("revision", f.Evidence.Revisions);
		}

		void IAirSortieObserver.Strike(Actor plane, Actor target, long decision, string route, string squad, bool ready, bool automatic)
		{
			if (plane.Owner != self || plane.IsDead || !plane.IsInWorld || target == null)
				return;

			if (decision != lastStrike)
			{
				lastStrike = decision;
				strikeDecisions++;
			}

			var now = world.WorldTick;
			if (flights.TryGetValue(plane, out var previous) && previous.ServiceTick >= 0 && previous.ServiceTick < now)
			{
				EndFlight(previous, "service");
				flights.Remove(plane);
			}

			var fresh = !flights.TryGetValue(plane, out var f);
			var health = plane.TraitOrDefault<IHealth>();
			if (fresh)
			{
				f = new Flight
				{
					Plane = plane, Intent = now, Sequence = ++serials.GetValue(plane, _ => new Serial()).Number,
					Value = plane.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0, Maximum = health?.MaxHP ?? 0
				};
				flights.Add(plane, f);
				f.Evidence.Observe(now, health?.HP ?? 0, f.Maximum);
			}

			f.Decision = decision;
			f.Objective = target;
			f.PriorActivity = plane.CurrentActivity;
			f.Requested = -1;
			if (!fresh && !f.Evidence.Revise())
			{
				suppressedRevisions++;
				return;
			}

			var row = FlightRow(f, fresh ? "air_sortie_order" : "air_sortie_revision")
				.Str("route", route).Str("squad", squad).Int("hp", health?.HP ?? -1)
				.Int("value", f.Value).Bool("ready", ready).Bool("automatic", automatic)
				.Int("x", plane.Location.X).Int("y", plane.Location.Y);
			if (target != null && target.IsInWorld && target.CanBeViewedByPlayer(self))
				row.Long("objective", target.ActorID).Int("tx", target.Location.X).Int("ty", target.Location.Y);
			sortieSink.Commit(row);
		}

		void IAirSortieObserver.Return(Actor plane, long decision)
		{
			if (!flights.TryGetValue(plane, out var f) || f.Requested >= 0)
				return;

			f.Requested = world.WorldTick;
			sortieSink.Commit(FlightRow(f, "air_sortie_return_requested").Long("return_decision", decision));
		}

		void INotifyDamage.Damaged(Actor victim, AttackInfo e)
		{
			if (sortieSink?.Enabled != true || victim == null || !flights.TryGetValue(victim, out var f) || victim.Owner != self)
				return;

			var hp = victim.TraitOrDefault<IHealth>();
			f.Evidence.Hit(world.WorldTick, IsTraitDisabled ? null : e.Damage?.Value, hp?.HP ?? -1, hp?.MaxHP ?? 0);
			if (e.Damage?.Value > 0)
			{
				f.Taken += e.Damage.Value;
				var source = e.Attacker;
				if (source == null || !source.IsInWorld || !source.CanBeViewedByPlayer(self))
					f.UnclassifiedTaken += e.Damage.Value;
				else if (source.Owner == self || self.IsAlliedWith(source.Owner))
					f.FriendlyTaken += e.Damage.Value;
				if (f.FirstHit < 0)
					f.FirstHit = world.WorldTick;
			}

			if (e.DamageState == DamageState.Dead)
				f.Loss = world.WorldTick;
		}

		void SortieApplied(Actor victim, AttackInfo e)
		{
			if (sortieSink?.Enabled != true || e.Attacker == null || !flights.TryGetValue(e.Attacker, out var f))
				return;

			if (e.Damage == null || e.Damage.Value <= 0 || e.Attacker.Owner != self)
				return;

			// AppliedDamage carries no launch identity. A prior flight or unconfirmed
			// execution makes assigning this hit to the latest order unsafe.
			if (f.Sequence != 1 || f.Departed < 0 || IsTraitDisabled || f.ServiceTick >= 0)
			{
				f.Unlinked++;
				unattributed++;
				return;
			}

			if (victim == null || !victim.IsInWorld || !victim.CanBeViewedByPlayer(self))
			{
				f.FogNominal += e.Damage.Value;
				f.FogHits++;
			}
			else if (victim.Owner.RelationshipWith(self) == PlayerRelationship.Enemy)
			{
				f.VisibleNominal += e.Damage.Value;
				f.VisibleHits++;
			}
		}

		static bool Service(Actor plane)
		{
			var air = plane.TraitOrDefault<Aircraft>();
			var pad = air?.ReservedActor;
			if (pad == null || !pad.IsInWorld || pad.IsDead || !air.AtLandAltitude ||
				(pad.Owner != plane.Owner && !plane.Owner.IsAlliedWith(pad.Owner)))
				return false;

			var activity = plane.CurrentActivity;
			return (activity is Resupply || activity?.ChildActivity is Resupply) &&
				(air.CanRearmAt(pad) || air.CanRepairAt(pad));
		}

		void ObserveSorties()
		{
			if (sortieSink?.Enabled != true || flights.Count == 0)
				return;

			var now = world.WorldTick;
			closed.Clear();
			foreach (var pair in flights)
			{
				var plane = pair.Key;
				var f = pair.Value;
				f.Evidence.Close(now);
				string reason = null;
				if (f.Loss >= 0)
				{
					if (now == f.Loss)
						continue;
					reason = "lost";
				}
				else if (f.ServiceTick >= 0 && now > f.ServiceTick)
					reason = "service";
				else if (plane.Owner != self)
					reason = "transfer";
				else if (!plane.IsInWorld || plane.IsDead)
					reason = "disappeared";
				else if (IsTraitDisabled)
					reason = "disabled";
				else
				{
					var health = plane.TraitOrDefault<IHealth>();
					f.Evidence.Observe(now, health?.HP ?? 0, health?.MaxHP ?? 0);
					if (f.Departed < 0 && plane.CurrentActivity is FlyAttack attack &&
						!ReferenceEquals(attack, f.PriorActivity) && attack.ChildActivity != null &&
						attack.TargetLineNodes(plane).Any(n => n.Target.Type == TargetType.Actor && n.Target.Actor == f.Objective))
					{
						f.Departed = now;
						sortieSink.Commit(FlightRow(f, "air_sortie_departed"));
					}

					if (f.Departed >= 0 && Service(plane))
						f.ServiceTick = now;
				}

				if (reason == null)
					continue;

				EndFlight(f, reason);
				closed.Add(plane);
			}

			foreach (var actor in closed)
				flights.Remove(actor);
		}

		void EndFlight(Flight f, string reason)
		{
			f.Evidence.Close(world.WorldTick, true);
			sortieSink.Commit(FlightRow(f, "air_sortie_end").Str("reason", reason)
				.Int("service_tick", f.ServiceTick).Int("intent", f.Intent).Int("departed", f.Departed).Int("return_requested", f.Requested)
				.Int("loss", f.Loss).Int("first_hit", f.FirstHit).Long("nominal_taken", f.Taken)
				.Long("friendly_taken_nominal", f.FriendlyTaken).Long("unclassified_taken_nominal", f.UnclassifiedTaken)
				.Long("effective_taken", f.Evidence.Effective).Long("unknown_taken", f.Evidence.Unknown)
				.Int("max_hp", f.Maximum).Int("value", f.Value).Int("dropped_revisions", f.Evidence.Dropped)
				.Bool("route_censored", f.Evidence.Dropped > 0).Int("unlinked", f.Unlinked));
			if (f.VisibleHits > 0)
				WriteNominal(f, true, f.VisibleNominal, f.VisibleHits);
			if (f.FogHits > 0)
				WriteNominal(f, false, f.FogNominal, f.FogHits);
		}

		void WriteNominal(Flight f, bool visible, long amount, int hits)
		{
			sortieSink.Commit(FlightRow(f, "air_sortie_damage").Bool("target_visible_at_hit", visible)
				.Bool("truth_only", !visible).Long("nominal", amount).Int("unknown_damage_events", hits));
		}

		void IBotDecisionFinalRows.WriteFinalRows(IBotDecisionSink sink, int tick)
		{
			if (sortieSink?.Enabled != true)
				return;

			foreach (var f in flights.Values)
				EndFlight(f, f.Loss >= 0 ? "lost" : (f.ServiceTick >= 0 && f.ServiceTick < tick ? "service" : "game_end"));
			flights.Clear();
			sink.Commit(BotDecisionLine.Begin("decision", tick, "air_sortie").Sortie("air_sortie_summary")
				.Int("seat", sortieSeat).Long("decision_count", decisionSequence).Long("strike_decisions", strikeDecisions)
				.Long("dropped_revisions", suppressedRevisions).Long("unattributed", unattributed));
		}
	}
}
#endif
