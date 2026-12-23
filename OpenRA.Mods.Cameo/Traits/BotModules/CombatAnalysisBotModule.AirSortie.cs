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
			public Aircraft Air;
			public IHealth Health;
			public LinkedListNode<Flight> Node;
			public long FirstDecision;
			public Actor Objective;
			public object PriorActivity;
			public int Sequence;
			public int Intent;
			public int LastVisit;
			public int MaxVisitGap;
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
		// DEV-only sampling. One world grant per tick, independent of bot count.
		// Rotate hosts and aircraft. Damage and terminal evidence are never sampled.
		sealed class VisitPool
		{
			public readonly Queue<CombatAnalysisBotModule> Hosts = new();
			public int Tick = -1;
		}

		static readonly ConditionalWeakTable<World, VisitPool> Pools = new();
		readonly LinkedList<Flight> pendingFlights = new();
		VisitPool visits;
		bool scheduled;
		long observationVisits;
		IBotDecisionSink sortieSink;
		long decisionSequence;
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
			strikeDecisions++;
			return ++decisionSequence;
		}

		BotDecisionLine FlightRow(Flight f, string topic)
		{
			return BotDecisionLine.Begin("decision", world.WorldTick, "air_sortie")
				.Sortie(topic).Int("seat", sortieSeat).Long("aircraft", f.Plane.ActorID)
				.Int("flight", f.Sequence).Long("order_decision", f.FirstDecision).Long("decision_seq", f.Decision).Int("revision", f.Evidence.Revisions);
		}

		void IAirSortieObserver.Strike(Actor plane, Actor target, long decision, string route, string squad, bool ready, bool automatic)
		{
			if (plane.Owner != self || plane.IsDead || !plane.IsInWorld || target == null)
				return;

			var now = world.WorldTick;
			if (flights.TryGetValue(plane, out var previous) && previous.ServiceTick >= 0 && previous.ServiceTick < now)
			{
				EndFlight(previous, "service");
				pendingFlights.Remove(previous.Node);
				flights.Remove(plane);
			}

			var fresh = !flights.TryGetValue(plane, out var f);
			var health = fresh ? plane.TraitOrDefault<IHealth>() : f.Health;
			if (fresh)
			{
				f = new Flight
				{
					Plane = plane, Air = plane.TraitOrDefault<Aircraft>(), Health = health, FirstDecision = decision,
					Intent = now, LastVisit = now, Sequence = ++serials.GetValue(plane, _ => new Serial()).Number,
					Value = plane.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0, Maximum = health?.MaxHP ?? 0
				};
				flights.Add(plane, f);
				f.Node = pendingFlights.AddLast(f);
				visits ??= Pools.GetValue(world, _ => new VisitPool());
				if (!scheduled)
				{
					visits.Hosts.Enqueue(this);
					scheduled = true;
				}
				f.Evidence.Observe(now, health?.HP ?? 0, f.Maximum);
			}

			if (f.Objective != target)
				f.PriorActivity = plane.CurrentActivity;
			f.Decision = decision;
			f.Objective = target;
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

		void IAirSortieObserver.Return(Actor plane)
		{
			if (!flights.TryGetValue(plane, out var f) || f.Requested >= 0)
				return;

			f.Requested = world.WorldTick;
			sortieSink.Commit(FlightRow(f, "air_sortie_return_requested").Long("return_decision", f.FirstDecision)
				.Long("return_request_seq", ++decisionSequence));
		}

		void INotifyDamage.Damaged(Actor victim, AttackInfo e)
		{
			if (sortieSink?.Enabled != true || victim == null || !flights.TryGetValue(victim, out var f) || victim.Owner != self)
				return;

			var hp = f.Health;
			f.Evidence.Hit(world.WorldTick, IsTraitDisabled ? null : e.Damage?.Value, hp?.HP ?? -1, hp?.MaxHP ?? 0);
			if (e.Damage?.Value > 0)
			{
				f.Taken += e.Damage.Value;
				var source = e.Attacker;
				if (source == null || !source.IsInWorld || !source.CanBeViewedByPlayer(self))
					f.UnclassifiedTaken += e.Damage.Value;
				else if (source.Owner == self || BotTeam.SameTeam(self, source.Owner))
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
			if (victim == null || !ReferenceEquals(victim, f.Objective) ||
				f.Sequence != 1 || f.Departed < 0 || IsTraitDisabled || f.ServiceTick >= 0)
			{
				f.Unlinked++;
				unattributed++;
				return;
			}

			if (!victim.IsInWorld || !victim.CanBeViewedByPlayer(self))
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

		static bool Service(Actor plane, Aircraft air)
		{
			var pad = air?.ReservedActor;
			if (pad == null || !pad.IsInWorld || pad.IsDead || !air.AtLandAltitude ||
				(pad.Owner != plane.Owner && !BotTeam.SameTeam(plane.Owner, pad.Owner)))
				return false;

			var activity = plane.CurrentActivity;
			return (activity is Resupply || activity?.ChildActivity is Resupply) &&
				(air.CanRearmAt(pad) || air.CanRepairAt(pad));
		}

		void ObserveSorties()
		{
			if (visits == null || visits.Tick == world.WorldTick || visits.Hosts.Count == 0)
				return;

			visits.Tick = world.WorldTick;
			var next = visits.Hosts.Dequeue();
			next.ObserveOne();
			next.scheduled = next.pendingFlights.Count != 0;
			if (next.scheduled)
				visits.Hosts.Enqueue(next);
		}

		void ObserveOne()
		{
			if (pendingFlights.Count == 0 || sortieSink?.Enabled != true)
				return;

			observationVisits++;
			var now = world.WorldTick;
			var f = pendingFlights.First.Value;
			pendingFlights.RemoveFirst();
			pendingFlights.AddLast(f.Node);
			var plane = f.Plane;
			f.MaxVisitGap = Math.Max(f.MaxVisitGap, now - f.LastVisit);
			f.LastVisit = now;
			f.Evidence.Close(now);
			string reason = null;
			if (f.Loss >= 0)
			{
				if (now == f.Loss)
					return;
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
				var health = f.Health;
				f.Evidence.Observe(now, health?.HP ?? 0, health?.MaxHP ?? 0);
				var activity = plane.CurrentActivity;
				var changed = !ReferenceEquals(activity, f.PriorActivity);
				f.PriorActivity = activity;
				if (f.Departed < 0 && changed && activity is FlyAttack attack && attack.ChildActivity != null &&
					attack.TargetLineNodes(plane).Any(n => n.Target.Type == TargetType.Actor && n.Target.Actor == f.Objective))
				{
					f.Departed = now;
					sortieSink.Commit(FlightRow(f, "air_sortie_departed"));
				}

				if (f.Departed >= 0 && Service(plane, f.Air))
					f.ServiceTick = now;
			}

			if (reason == null)
				return;

			EndFlight(f, reason);
			pendingFlights.Remove(f.Node);
			flights.Remove(plane);
		}

		void EndFlight(Flight f, string reason)
		{
			f.Evidence.Close(world.WorldTick, true);
			var gap = Math.Max(f.MaxVisitGap, world.WorldTick - f.LastVisit);
			sortieSink.Commit(FlightRow(f, "air_sortie_end").Str("reason", reason)
				.Int("max_visit_gap", gap)
				.Str("departure_status", AirSortieEvidence.Status(f.Departed, gap))
				.Str("service_status", AirSortieEvidence.Status(f.ServiceTick, gap))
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
			pendingFlights.Clear();
			sink.Commit(BotDecisionLine.Begin("decision", tick, "air_sortie").Sortie("air_sortie_summary")
				.Int("seat", sortieSeat).Long("decision_count", decisionSequence).Long("strike_decisions", strikeDecisions)
				.Long("observation_visits", observationVisits).Long("dropped_revisions", suppressedRevisions).Long("unattributed", unattributed));
		}
	}
}
#endif
