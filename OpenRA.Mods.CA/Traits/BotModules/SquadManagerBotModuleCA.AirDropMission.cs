#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		enum DropPhase { Out, Open, Strike, Board, Back, Recover, Wait }
		uint parkedId;
		int parkedUntil;
#if CAMEO_DEV_LOGGING
		int loggedParkDeadline;
#endif

		bool NoPlanExpired(Actor carrier, int now)
		{
			if (parkedId != carrier.ActorID || parkedUntil == 0)
			{
				parkedId = carrier.ActorID;
				parkedUntil = now + RefineryLearn.Resolve(RushLearnedKnobs(), "raid.drop_park_ticks", 4500, 1500, 9000);
			}

#if CAMEO_DEV_LOGGING
			if (now >= parkedUntil && loggedParkDeadline != parkedUntil)
			{
				loggedParkDeadline = parkedUntil;
				OpenRA.Log.Write("debug", $"DROP-EXIT t={now} carrier={carrier.ActorID} reason=no_safe_plan");
			}
#endif
			return now >= parkedUntil;
		}

		void Unpark(IBot bot, Actor carrier)
		{
			var cargo = carrier.Trait<Cargo>();
			if (cargo.CanUnload() && carrier.IsIdle)
				SquadOrderDoor.Issue(bot, new Order("Unload", carrier, false));
		}

		int dropAborts;
		uint retryCarrier;
		int dropRetry;
		bool dropAborted;
#if CAMEO_DEV_LOGGING
		long dropSnapshotUs;
		int dropSnapshotLog;
#endif

		DropPhase dropPhase;
		DropPermit flightPlan;
		IReadOnlyList<CPos> flightPath;
		int flightStep;
		int flightIssued;
		int flightDeadline;
		int dropProbe;
		int dropHealth;
		int dropIntelTick = -100;
		int dropSearchTick = -100;
		int dropFootTick;
		int dropEnd;
		bool rescueTried;
		CPos? blockedLeg;
		CPos emergencyCell;
		bool dropVolley;
		bool dropEmergency;
		readonly List<Actor> dropLive = [];

		public bool OwnsDrop(Actor actor) => actor == dropCarrier && DropEnabled && !IsTraitDisabled;

		bool RefreshDrop(int now)
		{
			if (now == dropIntelTick)
				return dropRegions != null;
			dropIntelTick = now;
#if CAMEO_DEV_LOGGING
			var stamp = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var ready = DropIntel();
#if CAMEO_DEV_LOGGING
			if (flightPlan != null && now > 10)
			{
				var us = (System.Diagnostics.Stopwatch.GetTimestamp() - stamp) * 1000000L / System.Diagnostics.Stopwatch.Frequency;
				dropSnapshotUs = Math.Max(dropSnapshotUs, us);
				if (now >= dropSnapshotLog || us >= 5000)
				{
					OpenRA.Log.Write("debug", $"DROP-INTEL t={now} carrier={dropCarrier?.ActorID} peak_us={dropSnapshotUs}");
					dropSnapshotLog = now + 250;
					dropSnapshotUs = 0;
				}
			}
#endif
			return ready;
		}

		DropPermit PlanDrop(ActorInfo type, CPos start, CPos home, int now)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("drop_plan");
#endif
			if (!RefreshDrop(now) || dropLethal == null)
				return null;

			long best = long.MinValue;
			CPos objective = default;
			CPos landing = default;
			uint id = 0;
			void Consider(uint key, CPos cell, int price)
			{
				if (price <= 0 || !World.Map.Contains(cell))
					return;

				foreach (var d in DropOffsets)
				{
					var candidate = cell + d * 5;
					if (!World.Map.Contains(candidate) || !Player.Shroud.IsExplored(candidate) ||
						DropCost(candidate) != 0 || dropLethal(candidate))
						continue;

					// Prefer a quiet approach on the side away from our base on equal net value.
					var threat = TankSneakExposure(candidate);
					var score = ((long)price - threat) * 4 + ((candidate - home).LengthSquared > (cell - home).LengthSquared ? 1 : 0);
					if (score <= 0 || score < best || (score == best && key >= id))
						continue;

					best = score;
					id = key;
					objective = cell;
					landing = candidate;
				}
			}

			foreach (var site in RaidObservedEconomy())
				if (site.Harvester || site.Refinery)
					Consider(site.ActorId, site.Location, site.Value);
			var obs = ArmedTeamObservation(Info.UseTeamVisibleEnemyScan, false);
			if (obs != null)
				foreach (var a in obs.VisibleEnemies)
					if (obs.IsVisibleTo(a, Player) && a.IsInWorld && !a.IsDead && Player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy &&
						a.Info.HasTraitInfo<BuildingInfo>() && (a.Info.HasTraitInfo<PowerInfo>() || a.Info.HasTraitInfo<ProductionInfo>() ||
						a.Info.HasTraitInfo<ITechTreePrerequisiteInfo>() || a.Info.HasTraitInfo<SupportPowerInfo>()))
						Consider(a.ActorID, a.Location, UnitValue(a));

			if (id == 0 || !Landing(type, landing, objective) || DropCost(start) != 0)
				return null;

			dropSearchTick = now;
			var path = DropFlight(start, landing, false);
			return path == null ? null : new DropPermit(type.Name, now + 100, id, objective, landing, home, path);
		}

		bool CurrentDrop(DropPermit plan, CPos start)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("drop_recheck");
#endif
			if (RaidSharedTargetResolve(plan.Target, out var seen) == RaidSharedTargetStatus.Gone ||
				(seen != null && (seen.Location - plan.Objective).LengthSquared > 4))
				return false;
			foreach (var cell in plan.Path)
			{
				if (!DropLegCA.Clear(start, cell, DropCost))
					return false;
				start = cell;
			}

			return true;
		}

		void PrepareDrop(IBot bot, IBotUnitLeases leases, int now)
		{
			if (dropOrder != null || now < dropProbe)
				return;
			dropProbe = now + 125;
			AirPermit = null;
			if (dropLoaded == null)
			{
				var pick = CensusCheapest(a => dropBuyer.DropTypes.ContainsKey(a.Name), a => dropBuyer.DropTypes[a.Name]);
				if (pick.Item == null || CensusInFlight(pick.Item.Name) > 0)
					return;
				var army = WholeRaidArmy(null, out var active);
				if (!AirDropAdmissionCA.Fits(army, active, dropBuyer.DropTypes[pick.Item.Name], Info.HarassCapPercent, true, false))
					return;
				var producer = World.GetActorById(pick.Queue.ActorId);
				var start = producer != null && producer.Owner == Player && producer != Player.PlayerActor ? producer.Location : initialBaseCenter;
				AirPermit = PlanDrop(pick.Item, start, initialBaseCenter, now);
				if (landingPending)
					dropProbe = now + 1;
				return;
			}

			var carrier = dropLoaded;
			if (leases.LeaseOf(carrier) != null)
				return;

			var ready = RefreshDrop(now);
			var plan = ready ? BoughtPermit : null;
			BoughtPermit = null;
			if (plan == null || plan.Type != carrier.Info.Name || (plan.Path[0] - carrier.Location).LengthSquared > 144 ||
				!CurrentDrop(plan, carrier.Location) || !Landing(carrier.Info, plan.Landing, plan.Objective))
				{
					if (landingPending)
					{
						BoughtPermit = plan;
						dropProbe = now + 1;
						return;
					}

					plan = ready ? PlanDrop(carrier.Info, carrier.Location, initialBaseCenter, now) : null;
					if (landingPending)
					{
						dropProbe = now + 1;
						return;
					}
				}

			if (plan == null)
			{
				if (NoPlanExpired(carrier, now) && BotMissionLease.Begin(leases, carrier, LeaseOwner, BotLeasePurpose.Mission, 100))
				{
					dropCarrier = carrier;
					dropWaiting = true;
					flightPlan = new DropPermit(carrier.Info.Name, now, 0, initialBaseCenter, initialBaseCenter, initialBaseCenter, Array.Empty<CPos>());
					dropAborted = false;
					dropEmergency = false;
					rescueTried = false;
					blockedLeg = null;
					dropHealth = RepairHealthPerMille(carrier);
					dropEnd = now + 1500;
					dropPhase = DropPhase.Recover;
					flightDeadline = now + 150;
					if ((carrier.Location - initialBaseCenter).LengthSquared <= 25)
						Unpark(bot, carrier);
					else
					{
						dropWaiting = false;
						flightPath = null;
						dropPhase = DropPhase.Back;
						flightDeadline = now + 25;
					}
				}
				return;
			}

			parkedUntil = 0;
			if (!BotMissionLease.Begin(leases, carrier, LeaseOwner, BotLeasePurpose.Mission, 100))
				return;
			dropCarrier = carrier;
			if (retryCarrier != carrier.ActorID)
				dropAborts = 0;
			retryCarrier = carrier.ActorID;
			StartFlight(plan, now);
		}

		void StartFlight(DropPermit plan, int now)
		{
			var carrier = dropCarrier;
			dropAborted = false;
			dropWaiting = false;
			parkedUntil = 0;
			flightPlan = plan;
			foreach (var passenger in carrier.Trait<Cargo>().Passengers)
				dropParty.Add(passenger);
#if CAMEO_DEV_LOGGING
			EarlyDropLaunch(plan, now); // EARLY_PLAY_ROW_01
#endif
			dropHealth = RepairHealthPerMille(carrier);
			dropVolley = false;
			dropEmergency = false;
			dropEnd = now + 4500;
			rescueTried = false;
			blockedLeg = null;
			dropFootTick = now;
			FlyDrop(plan.Path, DropPhase.Out, now);
		}

		void FlyDrop(IReadOnlyList<CPos> path, DropPhase phase, int now)
		{
			flightPath = path;
			flightStep = 0;
			flightIssued = -1;
			dropPhase = phase;
			flightDeadline = now + 1500;
		}

		void TurnDrop(int now, string reason)
		{
			dropAborted = (dropPhase == DropPhase.Out || dropPhase == DropPhase.Open) && !dropCarrier.Trait<Cargo>().IsEmpty();
			if (dropAborted)
			{
				dropAborts++;
#if CAMEO_DEV_LOGGING
				OpenRA.Log.Write("debug", $"DROP-ABORT t={now} carrier={dropCarrier.ActorID} reason={reason} retry={dropAborts}");
#endif
			}
			// Reverse only the actual outbound prefix. Reject a newly covered leg before issuing it.
			var back = new List<CPos>();
			for (var i = Math.Min(flightStep - 1, flightPlan.Path.Count - 1); i >= 0; i--)
				back.Add(flightPlan.Path[i]);
			var last = back.Count > 0 ? back[^1] : dropCarrier.Location;
			if ((last - flightPlan.Home).LengthSquared <= 144 && DropLegCA.Clear(last, flightPlan.Home, DropCost))
				back.Add(flightPlan.Home);
			FlyDrop(back, DropPhase.Back, now);
		}

		void DropOrder(IBot bot, Actor unit, string kind, CPos cell) =>
			SquadOrderDoor.Issue(bot, new Order(kind, unit, Target.FromCell(World, cell), false));

		void EscapeDrop(IBot bot, int now, Aircraft aircraft)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("drop_escape");
#endif
			var from = dropCarrier.Location;
			if (!rescueTried && now - dropSearchTick >= 25)
			{
				rescueTried = true;
				dropSearchTick = now;
				var route = DropFlight(from, flightPlan.Home, DropCost(from) > 0);
				if (route != null)
				{
					FlyDrop(route, DropPhase.Back, now);
					MoveDrop(bot, now, aircraft);
					return;
				}
			}

			// Emergency landing is local, never a straight flight across the map.
			CPos? best = null;
			var least = int.MaxValue;
			foreach (var cell in World.Map.FindTilesInCircle(from, 8).Prepend(from))
			{
				if (!Player.Shroud.IsVisible(cell) || dropLethal == null || dropLethal(cell))
					continue;
				var cost = DropCost(cell);
				if (cost < 0 || cost >= least || !aircraft.CanLand(cell))
					continue;
				if (cost == 0 && !DropLegCA.Clear(from, cell, DropCost, DropCost(from) > 0))
					continue;
				best = cell;
				least = cost;
				if (cost == 0)
					break;
			}

			if (best is CPos land)
			{
				DropOrder(bot, dropCarrier, "Land", land);
					dropEmergency = true;
				emergencyCell = land;
					dropPhase = DropPhase.Recover;
					flightDeadline = now + 200;
					return;
				}

			SquadOrderDoor.Issue(bot, new Order("Stop", dropCarrier, false));
			dropPhase = DropPhase.Back;
			flightPath = null;
			flightDeadline = now + 50;
		}

		void MoveDrop(IBot bot, int now, Aircraft aircraft)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("drop_move");
#endif
			var from = dropCarrier.Location;
			if (flightPath == null)
			{
				if (blockedLeg is CPos blocked && DropLegCA.Clear(from, blocked, DropCost))
					rescueTried = false;
				if (now >= flightDeadline)
					EscapeDrop(bot, now, aircraft);
				return;
			}

			var outbound = dropPhase == DropPhase.Out;
			while (flightStep < flightPath.Count && (flightPath[flightStep] - from).LengthSquared <= 1 &&
				(!outbound || flightStep + 1 < flightPath.Count || flightPath[flightStep] == from))
				flightStep++;

			if (!outbound && (from - flightPlan.Home).LengthSquared <= 25)
			{
				dropPhase = DropPhase.Recover;
				flightDeadline = now + 150;
				return;
			}

			if (flightStep == flightPath.Count && outbound)
			{
				if (!Landing(dropCarrier.Info, from, flightPlan.Objective) || !aircraft.CanLand(from, blockedByMobile: false))
				{
					if (landingPending)
						return;
					TurnDrop(now, "landing");
					return;
				}

				dropPhase = DropPhase.Open;
				flightDeadline = now + 175;
				flightIssued = -1;
				return;
			}

			if (flightStep == flightPath.Count || now >= flightDeadline ||
				!DropLegCA.Clear(from, flightPath[flightStep], DropCost, !outbound && DropCost(from) > 0))
			{
				if (outbound)
				{
					TurnDrop(now, "leg");
					MoveDrop(bot, now, aircraft);
				}
				else
				{
					if (flightStep < flightPath.Count && blockedLeg != flightPath[flightStep] &&
						!DropLegCA.Clear(from, flightPath[flightStep], DropCost))
					{
						blockedLeg = flightPath[flightStep];
						rescueTried = false;
					}

					EscapeDrop(bot, now, aircraft);
				}
				return;
			}

			if (flightIssued == flightStep)
				return;
			flightIssued = flightStep;
			DropOrder(bot, dropCarrier, outbound && flightStep + 1 == flightPath.Count ? "Land" : "Move", flightPath[flightStep]);
		}

		void WalkDrop(IBot bot, int now)
		{
			if (dropLethal == null)
				return;
			foreach (var member in dropLive)
			{
				if (!walking.TryGetValue(member, out var route))
					continue;
				var i = route.Next;
				if (i >= route.Path.Count)
					continue;
				if (i > 0 && member.Location != route.Path[i - 1] && !member.IsIdle)
					continue;
				if (dropLethal(route.Path[i]) || (member.Location - route.Path[i]).LengthSquared > 2)
				{
					walking.Remove(member);
					continue;
				}

				DropOrder(bot, member, "Move", route.Path[i]);
				walking[member] = (route.Path, i + 1);
			}

			if (now < dropFootTick || now - dropSearchTick < 25)
				return;
			// Round-robin, one survivor per grant. Never send a different locomotor down the leader's route.
			var walkers = dropLive.Where(a => !walking.ContainsKey(a) && (a.Location - flightPlan.Home).LengthSquared > 36).ToList();
			if (walkers.Count == 0)
				return;
			dropFootTick = now + 25;
			var unit = walkers[footCursor++ % walkers.Count];
			if (unit.TraitOrDefault<Mobile>() is not Mobile mobile)
				return;
			var start = unit.Location;
			bool Goal(CPos p) => (p - flightPlan.Home).LengthSquared <= 25;
			int Cost(CPos p) => p == start ? 0 : !Player.Shroud.IsExplored(p) || dropLethal(p) ?
				PathGraph.PathCostForInvalidPath : TankSneakExposure(p);
			List<CPos> Search(Func<CPos, int> cost) => mobile.PathFinder.FindPathToTargetCellByPredicate(unit, [start], Goal, BlockedByActor.None, cost);
			dropSearchTick = now;
			var answer = SafeRouteCA.For(Player).Find(new SafeRouteCA.Request(now, DropCaller, 0, 1, 2000,
				Cost, Search, NormalizeFrom: start, CountDistinct: true));
			if (answer.Status != SafeRouteCA.Status.Found)
				return;
			walking[unit] = (answer.Path, 1);
		}

		int footCursor;
		readonly Dictionary<Actor, (IReadOnlyList<CPos> Path, int Next)> walking = [];

		void ReleaseDrop(IBotUnitLeases leases, int now)
		{
#if CAMEO_DEV_LOGGING
			EarlyDropEnd(); // EARLY_PLAY_ROW_01
#endif
			foreach (var member in dropParty.OrderBy(a => a.ActorID))
				BotMissionLease.EndOwned(leases, member, LeaseOwner, BotLeasePurpose.Mission);
			if (dropCarrier != null)
				BotMissionLease.EndOwned(leases, dropCarrier, LeaseOwner, BotLeasePurpose.Mission);
			dropCarrier = null;
			dropWaiting = false;
			flightPlan = null;
			flightPath = null;
			dropParty.Clear();
			walking.Clear();
			dropLive.Clear();
			dropProbe = now + 250;
		}

		partial void DropMission(IBot bot, int now)
		{
			var leases = BotUnitLeases.Of(Player);
			if (leases == null)
				return;
			if (flightPlan == null)
			{
				PrepareDrop(bot, leases, now);
				return;
			}

			dropLive.Clear();
			foreach (var member in dropParty.OrderBy(a => a.ActorID))
				if (member.IsInWorld && !member.IsDead && member.Owner == Player &&
					BotMissionLease.Renew(leases, member, LeaseOwner, BotLeasePurpose.Mission, 100))
					dropLive.Add(member);

			if (now >= dropEnd)
			{
				ReleaseDrop(leases, now);
				return;
			}

			if (!RefreshDrop(now))
			{
				if (dropWaiting && dropCarrier != null && dropCarrier.IsInWorld && !dropCarrier.IsDead &&
					dropCarrier.Owner == Player && now >= dropRetry && NoPlanExpired(dropCarrier, now) &&
					(dropCarrier.Location - flightPlan.Home).LengthSquared <= 25 &&
					BotMissionLease.Renew(leases, dropCarrier, LeaseOwner, BotLeasePurpose.Mission, 100))
					Unpark(bot, dropCarrier);
				return;
			}
			if (dropCarrier == null || dropCarrier.IsDead || !dropCarrier.IsInWorld || dropCarrier.Owner != Player ||
				!BotMissionLease.Renew(leases, dropCarrier, LeaseOwner, BotLeasePurpose.Mission, 100))
			{
				dropCarrier = null;
				if (dropLive.All(a => (a.Location - flightPlan.Home).LengthSquared <= 36))
					ReleaseDrop(leases, now);
				else
					WalkDrop(bot, now);
				return;
			}

			var carrier = dropCarrier;
			var aircraft = carrier.Trait<Aircraft>();
			var cargo = carrier.Trait<Cargo>();
			var cell = carrier.Location;
			var health = RepairHealthPerMille(carrier);
			var hit = health < dropHealth;
			dropHealth = health;
			if (hit)
				rescueTried = false;
			if (dropPhase == DropPhase.Out && RaidSharedTargetResolve(flightPlan.Target, out _) == RaidSharedTargetStatus.Gone)
				TurnDrop(now, "gone");
			if (dropPhase != DropPhase.Wait && dropPhase != DropPhase.Back && dropPhase != DropPhase.Recover &&
				(hit || DropCost(cell) != 0 || (dropPhase != DropPhase.Out && (dropLethal == null || dropLethal(cell)))))
				TurnDrop(now, "damage_or_threat");

			switch (dropPhase)
			{
				case DropPhase.Out:
				case DropPhase.Back:
					MoveDrop(bot, now, aircraft);
					if (dropPhase == DropPhase.Back && dropLive.Count > 0)
						WalkDrop(bot, now);
					break;
				case DropPhase.Open:
					if (cargo.IsEmpty())
					{
						dropAborts = 0;
						dropPhase = DropPhase.Strike;
						flightDeadline = now + 250;
						flightIssued = -1;
					}
					else if (now >= flightDeadline || cell != flightPlan.Landing ||
						RaidSharedTargetResolve(flightPlan.Target, out _) == RaidSharedTargetStatus.Gone)
						TurnDrop(now, "open");
					else if (aircraft.AtLandAltitude && cargo.CanUnload() && flightIssued < 0)
					{
						SquadOrderDoor.Issue(bot, new Order("Unload", carrier, false));
						flightIssued = now;
					}
					break;
				case DropPhase.Strike:
					var target = RaidTargetResolve(flightPlan.Target);
					var answer = dropLive.Count == 0 ? HitAndRun.Action.Home :
						ObserveHit(dropLive, dropLive[0], flightPlan.Objective, target, dropLive.Count < dropParty.Count, 1, -1,
							dropVolley, HitRules()).Answer;
					if (target == null || (target.Location - cell).LengthSquared > 100 || now >= flightDeadline || answer is not (HitAndRun.Action.Stay or HitAndRun.Action.FinishVolley))
					{
						dropPhase = DropPhase.Board;
						flightDeadline = now + 100;
						flightIssued = -1;
					}
					else
					{
						dropVolley |= answer == HitAndRun.Action.FinishVolley;
						if (flightIssued < 0)
						{
							foreach (var member in dropLive)
								SquadOrderDoor.Issue(bot, new Order("Attack", member, Target.FromActor(target), false));
							flightIssued = now;
						}
					}
					break;
				case DropPhase.Board:
					if (now >= flightDeadline || dropLive.Count == 0)
						TurnDrop(now, "board");
					else if (flightIssued < 0)
					{
						foreach (var member in dropLive)
							if (cargo.CanLoad(member))
								SquadOrderDoor.Issue(bot, new Order("EnterTransport", member, Target.FromActor(carrier), false));
						flightIssued = now;
					}
					break;
				case DropPhase.Wait:
					if (cargo.IsEmpty() || DefenceWonHomeAlarm() || hit)
					{
						dropAborted = false;
						dropPhase = DropPhase.Recover;
						flightDeadline = now + 150;
					}
					else if (now >= dropRetry)
					{
						if (dropLive.Count != 0)
						{
							if (dropLive.All(a => (a.Location - flightPlan.Home).LengthSquared <= 36))
								ReleaseDrop(leases, now);
							else
								WalkDrop(bot, now);
							break;
						}
						var retry = PlanDrop(carrier.Info, cell, flightPlan.Home, now);
						if (landingPending)
							break;
						if (retry != null)
							StartFlight(retry, now);
						else if (NoPlanExpired(carrier, now))
						{
							dropAborted = false;
							dropPhase = DropPhase.Recover;
							flightDeadline = now + 150;
							Unpark(bot, carrier);
						}
						else
							dropRetry = now + 125;
					}

					break;
				case DropPhase.Recover:
					if (!dropEmergency && dropAborted && !cargo.IsEmpty() &&
						DropLegCA.WaitLoaded(dropAborts, DefenceWonHomeAlarm() || hit))
					{
						dropRetry = now + RefineryLearn.Resolve(RushLearnedKnobs(), "raid.drop_retry_ticks", 750, 250, 2250);
						dropEnd = dropRetry + 9500;
						dropWaiting = true;
						dropPhase = DropPhase.Wait;
						break;
					}
					if (dropEmergency && now < flightDeadline && (cell != emergencyCell || !aircraft.AtLandAltitude))
						break;
					if (!cargo.IsEmpty() && now < flightDeadline)
					{
						if (cargo.CanUnload() && (dropEmergency || (!hit && DropCost(cell) == 0)) && dropLethal != null && !dropLethal(cell) &&
							(!dropEmergency || aircraft.AtLandAltitude) && carrier.IsIdle)
							SquadOrderDoor.Issue(bot, new Order("Unload", carrier, false));
						break;
					}

					if (dropEmergency)
					{
						if (rescueTried && blockedLeg is CPos blocked && DropLegCA.Clear(cell, blocked, DropCost))
							rescueTried = false;
						if (rescueTried && cargo.IsEmpty() && (cell - flightPlan.Home).LengthSquared > 25)
						{
							WalkDrop(bot, now);
							return;
						}
						dropEmergency = false;
						if ((cell - flightPlan.Home).LengthSquared <= 25)
							break;
						EscapeDrop(bot, now, aircraft);
					}
					else if (dropLive.All(a => (a.Location - flightPlan.Home).LengthSquared <= 36))
						ReleaseDrop(leases, now);
					else
						WalkDrop(bot, now);
					break;
			}
		}
	}
}
