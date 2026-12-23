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
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TANK-SNEAK-01 (USER 12-08): one time per game a group of about 2000 credits of tanks, built as soon as a tank is buildable, sent along the outermost, least
	// observed lane (the map-edge ring) to the enemy backline to kill harvesters. An IPressurePlay: the budget is the director's grant of the shared allocation,
	// the units are claimed and moved only through the director's context (one authority, N3), and nothing is read that the seat cannot see (the observed economy,
	// its own shroud and its threat memory; never a hidden actor or a non-allied home cell). Pure rules: Squads/TankSneak.cs.
	public partial class SquadManagerBotModuleCA
	{
		const string TankSneakBudgetKnob = "ts.budget";
		const string TankSneakLaunchDelayKnob = "ts.launch_delay";
		const string TankSneakAbortRatioKnob = "ts.abort_ratio";
		const int TankSneakPickIntervalTicks = 100;

		AblationLatch ablateTankSneak;
		TankSneakPlay tankSneakPlay;
		ActorInfo tankSneakPick;
		int tankSneakPickTick = -TankSneakPickIntervalTicks;

		/// <summary>The play may start (Info switch and the DEV row ts_tank_sneak). A running play always finishes.</summary>
		internal bool TankSneakOn => Info.TankSneak && !ablateTankSneak.Off(Player, AblationIds.TankSneak);

		// Called once from TraitEnabled: registers the play and reads the public starts at load (PERF RULE: no first-use spike after tick 10).
		void TankSneakRegister()
		{
			if (!Info.TankSneak)
				return;

			InfantryRushStarts();
			PressureRegister(tankSneakPlay ??= new TankSneakPlay(this));
			if (Info.SneakRaidsMore)
				tankSneakPlay.PrepareRoles();
		}

		static int TankSneakCost(ActorInfo ai) => ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

		static bool IsSneakTankInfo(ActorInfo i) =>
			i.HasTraitInfo<MobileInfo>() && i.HasTraitInfo<AttackBaseInfo>() && !i.HasTraitInfo<AircraftInfo>() && !i.HasTraitInfo<HarvesterInfo>()
			&& !i.HasTraitInfo<BuildingInfo>() && !IsRushInfantryInfo(i) && i.TraitInfoOrDefault<MobileInfo>()?.Locomotor != "naval";

		/// <summary>The cheapest buildable armed vehicle at or above the tank price, looked up at most once per TankSneakPickIntervalTicks. Null = no tank is buildable yet.</summary>
		ActorInfo TankSneakPickTank()
		{
			var now = World.WorldTick;
			if (now - tankSneakPickTick < TankSneakPickIntervalTicks)
				return tankSneakPick;

			// T7: the census candidates, cheapest then ordinal name. The cache is stamped for a non-null pick in any state and for a null only on a Complete census.
			var result = CensusCheapest(ai => IsSneakTankInfo(ai) && !Info.SupportUnitTypes.Contains(ai.Name) && !Info.ExcludeFromSquadsTypes.Contains(ai.Name) && TankSneakCost(ai) >= Info.TankSneakMinTankCost,
				TankSneakCost);
			tankSneakPick = result.Item;
			if (ProductionCensusPick.ShouldCache(result))
				tankSneakPickTick = now;

			return tankSneakPick;
		}

		/// <summary>What the seat sees or remembers of the enemy at a cell (the merged threat grid); 0 with no provider.</summary>
		int TankSneakExposure(CPos cell) => threatProviders == null ? 0 : Math.Max(0, threatProviders.MergedThreatAt(cell));

		// Independent journeys share geometry and observation, never orders or lane history.
		public sealed class EngineerJourney
		{
			internal readonly Func<int, int> Draw;
			internal readonly RaidLaneBoard History = new();
			internal readonly HashSet<CPos> Visited = new();
			internal readonly List<(uint Id, int X, int Y, bool Harvester)> Sites = new();

			public EngineerJourney(Func<int, int> draw)
			{
				Draw = draw ?? throw new ArgumentNullException(nameof(draw));
			}
		}

		Func<CPos, bool> sneakExplored;

		static Func<CPos, bool> ExploredBy(SquadManagerBotModuleCA m) =>
			m.sneakExplored ??= s => m.Player.Shroud.IsExplored(s);

		public bool HasSneakStart
		{
			get
			{
				foreach (var cell in InfantryRushStarts())
					if (!Player.Shroud.IsExplored(cell))
						return true;

				return false;
			}
		}

		public int EngineerSneakExposure(CPos cell) => TankSneakExposure(cell);

		// A capture handoff already has a visible destination. Use the same lane geometry without
		// consuming an exploration destination or drawing from the tank play's lane stream.
		public List<CPos> EngineerRoute(Actor mover, EngineerJourney journey, CPos? visibleDestination = null)
		{
			if (IsTraitDisabled || mover.Owner != Player)
				return null;

			CPos dest;
			if (visibleDestination is CPos visible)
				dest = visible;
			else
			{
				var ctx = pressureContext ??= new PressureContext(this);
				if (!TankSneakPlay.SelectDestination(this, mover, ctx, journey.Sites, journey.Visited, out dest, true))
				{
					journey.Visited.Clear();
					return null;
				}

				journey.Visited.Add(dest);
			}

			var path = new SneakPath(this, journey).BuildRoute(mover, dest);
			path.Add(dest);
			return path;
		}

		readonly struct SneakPath
		{
			readonly SquadManagerBotModuleCA manager;
			readonly EngineerJourney journey;

			public SneakPath(SquadManagerBotModuleCA manager, EngineerJourney journey)
			{
				this.manager = manager;
				this.journey = journey;
			}

			bool RaidLanesOn => manager.RaidLanesOn;
			int TankSneakExposure(CPos cell) => manager.TankSneakExposure(cell);

			List<TankSneak.Pt> RaidLanesSneakArc(IReadOnlyList<TankSneak.Pt> ring, int from, int to, CPos start, CPos dest) =>
				manager.RaidLanesSneakArc(ring, from, to, start, dest, journey);

			public List<CPos> BuildRoute(Actor leader, CPos dest)
			{
				var m = this;
				var map = manager.World.Map;
				var b = map.Bounds;
				var ring = TankSneak.Ring(b.Left, b.Top, b.Right - 1, b.Bottom - 1, Math.Max(1, manager.Info.TankSneakRingInset), Math.Max(2, manager.Info.TankSneakRingStep));
				var result = new List<CPos>();
				if (ring.Count < 4)
					return result;

				var from = TankSneak.Nearest(ring, leader.Location.X, leader.Location.Y);
				var to = TankSneak.Nearest(ring, dest.X, dest.Y);
				// HARASS-LANES S2 (row raid_lanes_pick; switch ON only): the arc is a seeded pick over the two ring arcs and the static edge lanes
				// (RaidLanes), so a zero-exposure tie no longer sends every game along the same edge. Null or switch off: the old ChooseArc, unchanged.
				var arc = m.RaidLanesOn ? m.RaidLanesSneakArc(ring, from, to, leader.Location, dest) : null;
				arc ??= TankSneak.ChooseArc(ring, from, to, p => m.TankSneakExposure(new CPos(p.X, p.Y)));
				var mobile = leader.TraitOrDefault<Mobile>();
				foreach (var p in arc)
				{
					var c = new CPos(p.X, p.Y);
					if (!map.Contains(c) || (mobile != null && mobile.Locomotor.MovementCostForCell(c) == PathGraph.MovementCostForUnreachableCell))
						continue;

					result.Add(c);
				}

				return result;
			}
		}

		public static bool SneakStart(IReadOnlyList<CPos> starts, Func<CPos, bool> explored,
			HashSet<CPos> hopped, CPos from, out CPos dest, bool unexploredOnly = false)
		{
			dest = default;
			var best = long.MaxValue;
			var found = false;
			for (var passIndex = 0; passIndex < (unexploredOnly ? 1 : 2); passIndex++)
			{
				var pass = passIndex == 0; // unexplored starts first, then any (no per-call array)
				for (var index = 0; index < starts.Count; index++)
				{
					var s = starts[index];
					if (pass && explored(s))
						continue;

					var d = (long)(s.X - from.X) * (s.X - from.X) + (long)(s.Y - from.Y) * (s.Y - from.Y);
					if (d < best && (!hopped.Contains(s)))
					{
						best = d;
						dest = s;
						found = true;
					}
				}

				if (found)
					return true;
			}

			return false;
		}

		sealed partial class TankSneakPlay : IPressurePlay
		{
			readonly SquadManagerBotModuleCA m;
			PressurePayoff payoff = new();
			readonly List<uint> ids = new();
			readonly Dictionary<uint, (CPos Cell, bool Moved)> travelCells = new();
			readonly List<uint> stalledTravelMembers = new();
			TankSneak.Stage stage = TankSneak.Stage.Idle;
			List<CPos> route = new();
			CPos destination;
			int budget;
			int startTick;
			int readyTick = -1;
			int legIndex;
			int legTick;
			uint legLeader;
			int stationaryTimeouts;
			bool travelReplanned;
			long travelDeadline;
			long finalWindowDistance;
			int finalRenewals;
			int huntStart;
			int hops;
			int nextOrderTick;
			uint targetId;
			long startValue;
			bool retreating;

			public TankSneakPlay(SquadManagerBotModuleCA manager)
			{
				m = manager;
			}

			public string Id => "tank_sneak";

			// A running play is always ticked to its end, so a switch turned off mid-game never strands claimed units.
			public bool Enabled => m.TankSneakOn || (stage != TankSneak.Stage.Idle && stage != TankSneak.Stage.Done);

			public PressurePhase Phase => stage switch
			{
				TankSneak.Stage.Idle => PressurePhase.Idle,
				TankSneak.Stage.Forming => PressurePhase.Forming,
				TankSneak.Stage.Done => PressurePhase.Done,
				_ => PressurePhase.Underway,
			};

			public PressurePayoff Payoff => payoff;

			int Knob(string key, int prior, int min, int max) => RefineryLearn.Resolve(m.pressureKnobs, key, prior, min, max);

			public int BudgetWanted(in PressureView view)
			{
				if (stage == TankSneak.Stage.Idle && m.TankSneakOn && m.MoreRaidsOn)
					return WantRaid(view);

				if (stage != TankSneak.Stage.Idle || !m.TankSneakOn || m.TankSneakPickTank() == null)
					return 0;

				return Knob(TankSneakBudgetKnob, m.Info.TankSneakBudget, 1200, 4000);
			}

			public bool TryStart(in PressureView view, int budgetGranted, IPressureContext context)
			{
				if (stage == TankSneak.Stage.Idle && m.MoreRaidsOn)
					return choice != null && StartRaid(view, budgetGranted);

				if (stage != TankSneak.Stage.Idle || budgetGranted <= 0 || m.TankSneakPickTank() == null)
					return false;

				budget = budgetGranted;
				startTick = view.Tick;
				payoff.StartTick = view.Tick;
				stage = TankSneak.Stage.Forming;
				if (m.DecisionLogOn)
					m.TankSneakRow("form", 0, budgetGranted, default, null);

				return true;
			}

			public void Tick(in PressureView view, IPressureContext context)
			{
				if (repeat)
				{
					RaidTick(view, context);
					return;
				}

				var now = view.Tick;
				switch (stage)
				{
					case TankSneak.Stage.Forming:
						Form(now, context);
						break;
					case TankSneak.Stage.Travel:
						Travel(now, context);
						break;
					case TankSneak.Stage.Hunt:
						Hunt(now, context);
						break;
				}
			}

			// PERF RULE: no per-call allocation on the tick path. One reused buffer, refilled by each call; no caller keeps it across another Held() call.
			readonly List<Actor> heldBuf = new();
			readonly List<(uint Id, int X, int Y, bool Harvester)> destBuf = new();
			readonly List<(uint Id, int X, int Y, bool Harvester)> visibleBuf = new();
			readonly List<(uint Id, int X, int Y, bool Harvester)> rememberedBuf = new();

			List<Actor> Held()
			{
				heldBuf.Clear();
				if (!m.pressureSquads.TryGetValue(Id, out var squad))
					return heldBuf;

				foreach (var u in squad.Units)
					if (u.Actor != null && !u.Actor.IsDead && u.Actor.IsInWorld)
						heldBuf.Add(u.Actor);

				return heldBuf;
			}

			long PresentValue()
			{
				long sum = 0;
				foreach (var a in Held())
					sum += m.UnitValue(a);

				return sum;
			}

			// The lowest ActorID of the held units (a stable leader), or null; a plain loop, no LINQ.
			Actor Leader()
			{
				Actor best = null;
				foreach (var a in Held())
					if (best == null || a.ActorID < best.ActorID)
						best = a;

				return best;
			}

			void PruneIds(IPressureContext ctx)
			{
				var alive = ctx.Alive(Id, ids);
				ids.Clear();
				ids.AddRange(alive);
			}

			void Form(int now, IPressureContext ctx)
			{
				var tank = m.TankSneakPickTank();
				var cost = tank == null ? 0 : TankSneakCost(tank);
				var claimed = ctx.Claim(Id, PressureUnitCategory.Tank, 8, 0);
				foreach (var id in claimed)
					if (!ids.Contains(id))
						ids.Add(id);

				PruneIds(ctx);
				var present = PresentValue();

				// The unit builder builds the missing tanks (requested units count against the ask, PRESSURE-01).
				var requester = UnitBuilderPick.First(m.unitRequesters, tank);
				if (tank != null && requester != null && m.pressureBot != null)
				{
					var asked = requester.RequestedProductionCount(m.pressureBot, tank.Name)
						+ m.CensusInFlight(tank.Name);
					var demand = TankSneak.Demand(present, budget, cost, asked);
					for (var i = 0; i < demand; i++)
						requester.RequestUnitProduction(m.pressureBot, tank.Name);
				}

				// Complete: the budget is reached, or one more tank would not fit the grant.
				var complete = ids.Count > 0 && (TankSneak.BudgetReached(present, budget) || (cost > 0 && present + cost > budget));
				if (complete && readyTick < 0)
					readyTick = now;

				if (readyTick >= 0 && TankSneak.LaunchDue(now, readyTick, Knob(TankSneakLaunchDelayKnob, m.Info.TankSneakLaunchDelayTicks, 0, 900)))
				{
					Launch(now, ctx);
					return;
				}

				if (now - startTick > m.Info.TankSneakFormTimeoutTicks)
					End(now, ctx, "form_timeout");
			}

			void Launch(int now, IPressureContext ctx)
			{
				var leader = Leader();
				if (leader == null || !PickDestination(leader, ctx, out destination))
				{
					End(now, ctx, leader == null ? "no_units" : "no_destination");
					return;
				}

				startValue = PresentValue();
				payoff.CreditsSpent = (int)Math.Min(int.MaxValue, startValue);
				route = new SneakPath(m, null).BuildRoute(leader, destination);
				legIndex = 0;
				// Allow two windows per original leg, including the final approach, and
				// two spare windows for the single recovery. A replan cannot extend this.
				travelDeadline = now + 2L * Math.Max(1, m.Info.TankSneakLegTimeoutTicks) * (route.Count + 2L);
				stage = TankSneak.Stage.Travel;
				if (m.DecisionLogOn)
					m.TankSneakRow("travel", ids.Count, startValue, destination, null);

				QueueTravelLeg(now, ctx, leader);
			}

			bool PickDestination(Actor leader, IPressureContext ctx, out CPos dest)
				=> SelectDestination(m, leader, ctx, destBuf, hopped, out dest);

			public static bool SelectDestination(SquadManagerBotModuleCA m, Actor leader, IPressureContext ctx,
				List<(uint Id, int X, int Y, bool Harvester)> destBuf, HashSet<CPos> hopped, out CPos dest, bool skipVisitedSites = false)
			{
				dest = default;
				var sites = ctx.ObservedEconomy();
				if (sites.Count > 0)
				{
					var list = destBuf;
					list.Clear();
					foreach (var s in sites)
						if (!skipVisitedSites || !hopped.Contains(s.Location))
							list.Add((s.ActorId, s.Location.X, s.Location.Y, s.Kind == PressureSiteKind.EnemyHarvester));

					var i = TankSneak.PickTarget(list, leader.Location.X, leader.Location.Y);
					if (i >= 0)
					{
						dest = new CPos(list[i].X, list[i].Y);
						return true;
					}
				}

				return SneakStart(m.InfantryRushStarts(), ExploredBy(m), hopped, leader.Location, out dest, skipVisitedSites);
			}

			// The nearest public start position the seat has not explored (its own shroud), else the nearest one at all; none left = false.
			bool NextStart(CPos from, out CPos dest)
				=> SneakStart(m.InfantryRushStarts(), ExploredBy(m), hopped, from, out dest);

			readonly HashSet<CPos> hopped = new();

			bool AbortNow(Actor leader)
			{
				var seen = m.TankSneakExposure(leader.Location);
				var ratio = Knob(TankSneakAbortRatioKnob, m.Info.TankSneakAbortRatioPct, 10, 80);
				return TankSneak.AbortDue(PresentValue(), startValue, ratio, seen, Math.Clamp(m.Info.TankSneakEnemySeenPct, 100, 600));
			}

			// Common head of Travel and Hunt: prune the dead, end when none is left, turn back when the abort rule fires. True = the stage is handled this pass.
			bool Guard(int now, IPressureContext ctx)
			{
				PruneIds(ctx);
				var leader = Leader();
				if (leader == null)
				{
					End(now, ctx, "all_lost");
					return true;
				}

				if (retreating)
				{
					var d = leader.Location - m.Player.HomeLocation;
					if (d.LengthSquared <= 100 || now - legTick > 900)
						End(now, ctx, "retreated");

					return true;
				}

				if (AbortNow(leader))
				{
					retreating = true;
					legTick = now;
					ctx.Move(Id, ids, m.Player.HomeLocation, false);
					return true;
				}

				return false;
			}

			CPos TravelTarget => legIndex < route.Count ? route[legIndex] : destination;

			void QueueTravelLeg(int now, IPressureContext ctx, Actor leader)
			{
				legTick = now;
				legLeader = leader.ActorID;
				var attackMove = legIndex >= route.Count;
				if (attackMove)
					finalWindowDistance = FinalGroupDistanceSquared();
				else
					ObserveTravelMovement(reset: true);

				var queued = ctx.Move(Id, ids, TravelTarget, attackMove);
				TravelLegRow(queued > 0 ? "leg_queued" : "leg_queue_empty", leader, TravelTarget, queued);
			}

			bool ObserveTravelMovement(bool reset = false)
			{
				var groupMoved = false;
				foreach (var member in Held())
				{
					var cell = member.Location;
					var moved = !reset && travelCells.TryGetValue(member.ActorID, out var previous) &&
						(previous.Moved || previous.Cell != cell);
					travelCells[member.ActorID] = (cell, moved);
					groupMoved |= moved;
				}

				return groupMoved;
			}

			bool ReleaseStalledTravelMembers(IPressureContext ctx, Actor leader, int arriveSquared)
			{
				// Called only when a still-held member moved this window. A member
				// already at the leg destination can wait there for the others.
				stalledTravelMembers.Clear();
				var leaderReleased = false;
				long releasedValue = 0;
				foreach (var member in Held())
				{
					if (!travelCells.TryGetValue(member.ActorID, out var sample) || sample.Moved ||
						(member.Location - TravelTarget).LengthSquared <= arriveSquared)
						continue;

					stalledTravelMembers.Add(member.ActorID);
					releasedValue += m.UnitValue(member);
					leaderReleased |= member == leader;
					TravelLegRow("leg_member_released", member, TravelTarget);
				}

				if (stalledTravelMembers.Count > 0)
				{
					ctx.Release(Id, stalledTravelMembers);
					startValue = TankSneak.StrengthAfterRelease(startValue, releasedValue);
					foreach (var id in stalledTravelMembers)
					{
						ids.Remove(id);
						travelCells.Remove(id);
					}
				}

				return leaderReleased;
			}

			void Travel(int now, IPressureContext ctx)
			{
				if (Guard(now, ctx))
					return;

				var leader = Leader();
				if (now >= travelDeadline)
				{
					TravelLegRow("travel_deadline", leader, TravelTarget);
					End(now, ctx, "travel_deadline");
					return;
				}

				var arrive = Math.Max(2, m.Info.TankSneakArriveCells);
				var arriveSquared = arrive * arrive;
				if (legIndex >= route.Count)
				{
					TravelFinalLeg(now, ctx, leader, arriveSquared);
					return;
				}

				var groupMoved = ObserveTravelMovement();
				if (groupMoved)
					stationaryTimeouts = 0;

				if (legLeader != leader.ActorID)
				{
					// A replacement leader's position is not movement by the old one.
					TravelLegRow("leg_leader_changed", leader, TravelTarget);
					stationaryTimeouts = 0;
					QueueTravelLeg(now, ctx, leader);
					return;
				}

				if ((leader.Location - TravelTarget).LengthSquared <= arriveSquared)
				{
					TravelLegRow("leg_arrived", leader, TravelTarget);
					legIndex++;
					QueueTravelLeg(now, ctx, leader);
					return;
				}

				if (now - legTick <= m.Info.TankSneakLegTimeoutTicks)
					return;

				TravelLegRow(groupMoved ? "leg_timeout_moved" : "leg_timeout_still", leader, TravelTarget, checkTerrain: true);
				if (groupMoved && ReleaseStalledTravelMembers(ctx, leader, arriveSquared))
				{
					// The old leader's timeout does not decide the remaining group's
					// result. Give its new leader a window for the same leg.
					var replacement = Leader();
					if (replacement != null)
						QueueTravelLeg(now, ctx, replacement);
					else
						End(now, ctx, "all_lost");

					return;
				}

				if (!groupMoved)
				{
					if (travelReplanned)
					{
						End(now, ctx, "stuck_after_replan");
						return;
					}

					if (++stationaryTimeouts >= 2)
					{
						travelReplanned = true;
						TravelLegRow("leg_replan", leader, TravelTarget);
						route = new SneakPath(m, null).BuildRoute(leader, destination);
						legIndex = 0;
						// The shared builder can begin with the current edge anchor. That anchor
						// must not clear the retry before a new leg has actually been attempted.
						while (legIndex < route.Count && (leader.Location - route[legIndex]).LengthSquared <= arriveSquared)
							legIndex++;

						QueueTravelLeg(now, ctx, leader);
						return;
					}
				}

				// Keep the existing timeout skip for intermediate legs.
				legIndex++;
				QueueTravelLeg(now, ctx, leader);
			}

			long FinalGroupDistanceSquared()
			{
				// The closest held unit is the front of the group. Losing a member
				// cannot improve this distance without movement by a survivor.
				var distance = long.MaxValue;
				foreach (var member in Held())
					distance = Math.Min(distance, (member.Location - destination).LengthSquared);

				return distance;
			}

			void TravelFinalLeg(int now, IPressureContext ctx, Actor leader, int arriveSquared)
			{
				var expired = now - legTick > m.Info.TankSneakLegTimeoutTicks;
				var groupDistance = FinalGroupDistanceSquared();
				switch (TankSneak.DecideFinalLeg(groupDistance, arriveSquared,
					expired, finalWindowDistance, groupDistance, finalRenewals))
				{
					case TankSneak.FinalLegAction.Arrived:
						TravelLegRow("leg_arrived", leader, destination);
						stage = TankSneak.Stage.Hunt;
						huntStart = now;
						if (m.DecisionLogOn)
							m.TankSneakRow("hunt", ids.Count, startValue, default, null);

						break;

					case TankSneak.FinalLegAction.Renew:
						finalRenewals++;
						TravelLegRow("final_leg_renewed", leader, destination, checkTerrain: true, groupDistanceSquared: groupDistance);
						QueueTravelLeg(now, ctx, leader);
						break;

					case TankSneak.FinalLegAction.Release:
						TravelLegRow(groupDistance < finalWindowDistance ? "final_leg_renewals_used" : "final_leg_no_progress",
							leader, destination, checkTerrain: true, groupDistanceSquared: groupDistance);
						End(now, ctx, "final_leg_timeout");
						break;
				}
			}

			[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
			void TravelLegRow(string reason, Actor leader, CPos target, int queued = -1, bool checkTerrain = false, long groupDistanceSquared = -1)
			{
#if CAMEO_DEV_LOGGING
				var row = m.PressureLine("ts", reason, null, true);
				if (row == null)
					return;

				var terrain = "not_checked";
				if (checkTerrain)
				{
					var mobile = leader.TraitOrDefault<Mobile>();
					terrain = mobile == null ? "unknown" :
						mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, leader.Location, target) ? "connected" : "disconnected";
				}

				// Correlate with optional issuer_join_v1 by seat, enqueue tick, member, order
				// and destination. Queued and terrain-connected do not prove delivery.
				if (groupDistanceSquared >= 0)
					row.Long("window_distance_sq", finalWindowDistance).Long("group_distance_sq", groupDistanceSquared)
						.Int("renewals", finalRenewals);

				m.CommitPressure(row.Long("actor_id", leader.ActorID).Int("queue_tick", legTick)
					.Int("x", leader.Location.X).Int("y", leader.Location.Y).Int("dest_x", target.X).Int("dest_y", target.Y)
					.Int("leg", legIndex).Str("order", legIndex < route.Count ? "Move" : "AttackMove")
					.Int("queued_members", queued).Str("terrain", terrain));
#endif
			}

			void Hunt(int now, IPressureContext ctx)
			{
				if (Guard(now, ctx))
					return;

				if (now - huntStart > m.Info.TankSneakHuntTicks)
				{
					End(now, ctx, "hunt_expired");
					return;
				}

				var leader = Leader();
				var sites = ctx.ObservedEconomy();
				// No kill is inferred here: the observed economy cannot tell a destroyed harvester or refinery from a captured, sold, re-owned or merely unseen one, so nothing is credited and the outcome stays Unknown.
				var visible = visibleBuf;
				visible.Clear();
				var remembered = rememberedBuf;
				remembered.Clear();
				foreach (var s in sites)
				{
					var harvester = s.Kind == PressureSiteKind.EnemyHarvester;
					if (ctx.TryResolve(s.ActorId, out var cell, out var visibleNow) && visibleNow)
					{
						visible.Add((s.ActorId, cell.X, cell.Y, harvester));
					}
					else
						remembered.Add((s.ActorId, s.Location.X, s.Location.Y, harvester));
				}

				var pool = visible.Count > 0 ? visible : remembered;
				var pick = TankSneak.PickTarget(pool, leader.Location.X, leader.Location.Y);
				if (pick >= 0)
				{
					if (pool[pick].Id != targetId || now >= nextOrderTick)
					{
						targetId = pool[pick].Id;
						nextOrderTick = now + 75;
						ctx.Move(Id, ids, new CPos(pool[pick].X, pool[pick].Y), true);
					}

					return;
				}

				// Nothing seen or remembered here: scout on to the next public start (at most three hops), then the hunt ends by its own clock.
				if (hops < 3 && now >= nextOrderTick)
				{
					hopped.Add(destination);
					hops++;
					nextOrderTick = now + 75;
					if (NextStart(leader.Location, out var next))
					{
						destination = next;
						ctx.Move(Id, ids, destination, true);
					}
				}
			}

			// Every end path scores the same way: Unknown unless a kill was OBSERVED (EnemyEconDamage > 0). A non-kill ending is never a known zero.
			void End(int now, IPressureContext ctx, string reason)
			{
				payoff.EndTick = now;
				payoff.EndReason = reason;
				payoff.Outcome = payoff.EnemyEconDamage > 0 ? PressureOutcome.Success : PressureOutcome.Unknown;
				if (startValue > 0)
					payoff.OwnValueLost = (int)Math.Min(int.MaxValue, Math.Max(0, startValue - PresentValue()));

				if (repeat)
				{
					FinishRaid(now, reason);
					ids.Clear();
					foreach (var member in Held())
						ids.Add(member.ActorID);
				}
				else if (m.DecisionLogOn)
					m.TankSneakRow("end", ids.Count, startValue, default, reason);

				if (ids.Count > 0)
					ctx.Release(Id, ids);

				ids.Clear();
				travelCells.Clear();
				stalledTravelMembers.Clear();
				if (repeat)
					ResetRaid();
				else
					stage = TankSneak.Stage.Done;
			}
		}
	}
}
