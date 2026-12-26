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
using OpenRA.Mods.Common;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string SneakRaidSharedRoute = "sneak_raids_shared_route_01";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TankSneak uses the shared safe route for repeated strikes and return legs.")]
		public readonly bool SneakRaidSharedRoute = false;
	}

	public partial class SquadManagerBotModuleCA
	{
		internal static bool InFiringRing(long distanceSquared, int reach, bool allowCentre = false) =>
			(reach > 0 || allowCentre) && (allowCentre || distanceSquared > 0) && distanceSquared <= (long)reach * reach;

		internal struct RaidHomeBudget
		{
			internal int Remaining;
			internal long Until;

			internal RaidHomeBudget(int now, int ringCount)
			{
				Remaining = 2 * Math.Max(4, ringCount) + 8;
				Until = (long)now + 900;
			}

			internal bool Stalled(int now) => now >= Until;

			internal void Accepted(int now)
			{
				Remaining--;
				Until = (long)now + 900;
			}
		}

		// Keep bends. Aim through intermediate samples on a straight, splitting at twelve cells.
		internal static CPos RaidHomeHop(CPos from, IReadOnlyList<CPos> arc, ref int index, CPos home)
		{
			while (index < arc.Count && (arc[index] - from).LengthSquared <= 49)
				index++;

			if (index == arc.Count)
				return RaidHop(from, home);

			var aim = arc[index];
			while (index + 1 < arc.Count)
			{
				var next = arc[index + 1];
				if (!((aim.X == next.X && Math.Abs(from.X - aim.X) <= 7 && (next.Y - aim.Y) * (aim.Y - from.Y) > 0) ||
					(aim.Y == next.Y && Math.Abs(from.Y - aim.Y) <= 7 && (next.X - aim.X) * (aim.X - from.X) > 0)))
					break;

				if (RaidHop(from, aim) != aim)
					break;

				aim = next;
				index++;
			}

			return RaidHop(from, aim);
		}

		internal static CPos RaidHop(CPos from, CPos goal)
		{
			var dx = goal.X - from.X;
			var dy = goal.Y - from.Y;
			var span = Math.Max(Math.Abs(dx), Math.Abs(dy));
			return span <= 12 ? goal : new CPos(from.X + dx * 12 / span, from.Y + dy * 12 / span);
		}

		internal static void RaidWaypoints(List<CPos> output, IReadOnlyList<CPos> cells)
		{
			for (var i = 0; i < cells.Count; i++)
			{
				var cell = cells[i];
				var bend = i > 0 && i + 1 < cells.Count &&
					(cell.X - cells[i - 1].X != cells[i + 1].X - cell.X || cell.Y - cells[i - 1].Y != cells[i + 1].Y - cell.Y);
				if (output.Count == 0 || (cell != output[^1] &&
					(bend || i == cells.Count - 1 || (cell - output[^1]).LengthSquared >= 64)))
					output.Add(cell);
			}
		}

		AblationLatch ablateSneakRaidSharedRoute;
		bool SneakRaidSharedRouteOn => Info.SneakRaidSharedRoute && !ablateSneakRaidSharedRoute.Off(Player, AblationIds.SneakRaidSharedRoute);

		sealed partial class TankSneakPlay
		{
			const string SharedRaidCaller = "tank_sneak";
			const int SharedRaidCellLimit = 2000;
			const int SharedRaidCandidates = 3;

			readonly List<uint> sharedTried = new(SharedRaidCandidates);
			PressureSite? deferredSite;
			CPos committedSite;
			bool sharedRouteArmed, sharedEscapeAsked;
			IReadOnlyList<CPos> sharedEscapePath;
			int sharedEscapeLeg;
			int sharedWaitStart = -1;
			bool sharedFollow;
			int homeRingCount;

			bool SharedRoutes => sharedRouteArmed;

			void ResetSharedRaid()
			{
				planned.Clear();
				sharedRouteArmed = sharedEscapeAsked = sharedFollow = false;
				sharedEscapePath = null;
				sharedEscapeLeg = 0;
				sharedWaitStart = -1;
				sharedTried.Clear();
				deferredSite = null;
			}

			int SharedWeaponReach(PressureSite site, IReadOnlyList<Actor> members, Actor single = null)
			{
				ActorInfo info = null;
				if (m.RaidSharedTargetResolve(site.ActorId, out var seen) == RaidSharedTargetStatus.Visible)
					info = seen.Info;
				else if (m.Player.FrozenActorLayer?.FromID(site.ActorId) is { IsValid: true, Hidden: false } frozen)
					info = frozen.Info;

				var profile = info == null ? null : BotUnitProfiles.Get(m.World.Map.Rules, info);
				var reach = 0;
				foreach (var member in members)
				{
					if (single != null && member != single)
						continue;

					foreach (var weapon in BotUnitProfiles.Get(m.World.Map.Rules, member.Info).Weapons)
						if (weapon.MainDamage > 0 && (profile == null || weapon.CanTarget(profile.TargetTypes)))
							reach = Math.Max(reach, weapon.Range.Length);
				}

				// For an untyped remembered site, use an adjacent firing position rather than assume a long-range weapon applies.
				return profile == null ? Math.Min(reach, WDist.FromCells(1).Length) : reach;
			}

			bool SharedSiteExists(PressureSite site) =>
				m.RaidSharedTargetResolve(site.ActorId, out _) != RaidSharedTargetStatus.Gone && m.World.Map.Contains(site.Location);

			bool SharedSiteAllowed(PressureSite site, long ceiling) =>
				SharedSiteExists(site) && m.TankSneakExposure(site.Location) <= ceiling;

			RaidPickCA? PickSharedSite(IPressureContext ctx, CPos from, long ceiling, bool preferNew, bool returning = true) =>
				PickRaidSite(ctx, from, ceiling, true, returning, preferNew);

			readonly List<CPos> corridor = new();
			readonly List<CPos> planned = new();
			int via;
			(uint Leader, CPos Goal, int Reach, bool Attack, bool Arc) planKey;

			void BeginCorridor(Actor leader, CPos goal, bool arc)
			{
				corridor.Clear();
				planned.Clear();
				via = 0;
				homeRingCount = 0;
				planned.Add(leader.Location);
				if (!arc || (leader.Location - goal).LengthSquared <= 144)
					return;

				var map = m.World.Map;
				var b = map.Bounds;
				var ring = TankSneak.Ring(b.Left, b.Top, b.Right - 1, b.Bottom - 1,
					Math.Max(1, m.Info.TankSneakRingInset), Math.Max(2, m.Info.TankSneakRingStep));
				homeRingCount = ring.Count;
				if (ring.Count < 4)
					return;

				var first = TankSneak.Nearest(ring, leader.Location.X, leader.Location.Y);
				var last = TankSneak.Nearest(ring, goal.X, goal.Y);
				foreach (var p in TankSneak.Arc(ring, first, last, (last - first + ring.Count) % ring.Count <= ring.Count / 2))
				{
					var cell = new CPos(p.X, p.Y);
					if (map.Contains(cell))
						corridor.Add(cell);
				}
			}

			SafeRouteCA.Result FindSharedRaidRoute(int now, Actor leader, CPos goal, int reach, bool approach, bool arc = true)
			{
				var key = (leader.ActorID, goal, reach, approach, arc);
				if (planned.Count == 0 || !SamePlan(key) || (leader.Location - planned[0]).LengthSquared > 49)
				{
					planKey = key;
					BeginPlanClock(now);
					BeginCorridor(leader, goal, arc);
				}

				LeaveEdgeWhenLate(now, approach); // RAID-LAUNCH-01
				var from = planned[^1];
				while (via < corridor.Count && (corridor[via] - from).LengthSquared <= 4)
					via++;

				var hop = RaidHop(from, via < corridor.Count ? corridor[via] : goal);
				var final = via == corridor.Count && hop == goal;
				var leg = SearchSharedLeg(now, leader, from, hop, final ? reach : WDist.FromCells(2).Length, final && approach);
				if (leg.Status == SafeRouteCA.Status.Deferred)
					return leg;

				if (leg.Status != SafeRouteCA.Status.Found || leg.Path.Count == 0 || (!final && leg.Path[^1] == from))
				{
					// RAID-LAUNCH-01: the edge route is blocked here. Leave it and go straight from this point, once; the legs found so far are kept.
					if (!final && LeaveEdge(approach))
						return new SafeRouteCA.Result(SafeRouteCA.Status.Deferred, [], leg.Cells);

					planned.Clear();
					return new SafeRouteCA.Result(leg.Status == SafeRouteCA.Status.Found ? SafeRouteCA.Status.NoPath : leg.Status, [], leg.Cells);
				}

				RaidWaypoints(planned, leg.Path);
				if (!final && via < corridor.Count && hop == corridor[via])
					via++;
				if (!final)
					return new SafeRouteCA.Result(SafeRouteCA.Status.Deferred, [], leg.Cells);

				var path = planned.ToArray();
				planned.Clear();
				return new SafeRouteCA.Result(SafeRouteCA.Status.Found, path, leg.Cells);
			}

			SafeRouteCA.Result SearchSharedLeg(int now, Actor leader, CPos start, CPos goal, int reach, bool approach)
			{
#if CAMEO_DEV_LOGGING
				using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("raid_leg");
#endif
				var service = SafeRouteCA.For(m.Player);
				if (!service.Left(now, SharedRaidCaller, 1))
					return new SafeRouteCA.Result(SafeRouteCA.Status.Deferred, [], 0);

				var mobile = leader.TraitOrDefault<Mobile>();
				var lethal = m.Player.PlayerActor.TraitsImplementing<IBotKnownLethalRoute>().FirstEnabledTraitOrDefault()?.KnownLethalRoute(null, 0);
				if (mobile == null || lethal == null || (approach && reach <= 0))
					return new SafeRouteCA.Result(SafeRouteCA.Status.NoPath, [], 0);

				var map = m.World.Map;
				var goalPos = map.CenterOfCell(goal);
				var remembered = new Dictionary<CPos, int>();
				int Exposure(CPos cell)
				{
					if (!remembered.TryGetValue(cell, out var value))
						remembered.Add(cell, value = m.TankSneakExposure(cell));

					return value;
				}

				bool Goal(CPos cell) => (!approach || cell != goal) && map.Contains(cell) &&
					InFiringRing((map.CenterOfCell(cell) - goalPos).HorizontalLengthSquared, reach, !approach) &&
					m.Player.Shroud.IsExplored(cell) && !lethal(cell) && Exposure(cell) <= bar;

				int Cost(CPos cell)
				{
					if (cell == start)
						return 0;

					if (!m.Player.Shroud.IsExplored(cell) || lethal(cell))
						return PathGraph.PathCostForInvalidPath;

					var threat = Exposure(cell);
					if (threat > bar)
						return PathGraph.PathCostForInvalidPath;

					return threat;
				}

				List<CPos> Search(Func<CPos, int> cost) => mobile.PathFinder.FindPathToTargetCellByPredicate(
					leader, [start], Goal, BlockedByActor.None, cost);

				return service.Find(new SafeRouteCA.Request(now, SharedRaidCaller, 0, 1, SharedRaidCellLimit,
					Cost, Search, NormalizeFrom: start, CountDistinct: true));
			}

			bool TrySharedStrike(int now, IPressureContext ctx, Actor leader, RaidPickCA pick, long ceiling, bool first)
			{
				var site = pick.Site;
				var result = FindSharedRaidRoute(now, leader, site.Location, SharedWeaponReach(site, Held()), true);
				SharedRaidRow("strike", site.ActorId, result, now);
				if (result.Status == SafeRouteCA.Status.Deferred)
				{
					deferredSite = site;
					return false;
				}

				deferredSite = null;
				if (result.Status != SafeRouteCA.Status.Found || !SharedSiteAllowed(site, ceiling))
				{
					if (sharedTried.Count < SharedRaidCandidates)
						sharedTried.Add(site.ActorId);
					return false;
				}

				if (first)
				{
					startValue = PresentValue();
					payoff.CreditsSpent = (int)Math.Min(int.MaxValue, startValue);
					hitRun = true;
				}

				CommitRaidSite(pick);
				sharedFollow = false;
				committedSite = site.Location;
				sharedTried.Clear();
				StartStrike();
				SetSharedRoute(now, ctx, leader, result.Path);
				travelDeadline = now + 2L * Math.Max(1, m.Info.TankSneakLegTimeoutTicks) * (route.Count + 2L) + m.Info.TankSneakHuntTicks;
				return true;
			}

			void SetSharedRoute(int now, IPressureContext ctx, Actor leader, IReadOnlyList<CPos> path)
			{
				route.Clear();
				route.AddRange(path);
				stage = TankSneak.Stage.Travel;
				blocked = false;
				legIndex = route.Count > 1 ? 1 : 0;
				SendLeg(now, ctx, leader);
			}

			RaidHomeBudget homeBudget;
			uint homeMover;

			void SharedHomeTick(int now, IPressureContext ctx, Actor leader)
			{
				if (lastAnchor)
				{
					FinishReturn(now, ctx, leader);
					return;
				}

				var mover = leader;
				if ((leader.Location - destination).LengthSquared <= 100)
				{
					mover = Held().FirstOrDefault(u => (u.Location - destination).LengthSquared > 100);
					if (mover == null)
					{
						End(now, ctx, returnReason);
						return;
					}

					via = corridor.Count;
				}

				if (homeBudget.Stalled(now))
				{
					FinishReturn(now, ctx, leader);
					return;
				}

				// An accepted leg is already moving. Rejoin from live position after a timeout
				// or leader change, keeping the remaining corridor and the absolute leg budget.
				if (legIndex < route.Count && mover.ActorID == homeMover && now - legTick <= m.Info.TankSneakLegTimeoutTicks)
				{
					var arrive = Math.Max(2, m.Info.TankSneakArriveCells);
					if ((mover.Location - route[legIndex]).LengthSquared > (long)arrive * arrive)
						return;
					if (++legIndex < route.Count)
					{
						SendLeg(now, ctx, mover);
						return;
					}
				}

				route.Clear();
				if (homeBudget.Remaining <= 0)
				{
					FinishReturn(now, ctx, leader);
					return;
				}

				if (now < nextOrderTick)
					return;

				var from = mover.Location;
				var next = via;
				var hop = RaidHomeHop(from, corridor, ref next, destination);
				var result = SearchSharedLeg(now, mover, from, hop, WDist.FromCells(2).Length, false);
				SharedRaidRow("home", 0, result, now);
				if (result.Status != SafeRouteCA.Status.Found || result.Path.Count == 0 || result.Path[^1] == from)
				{
					nextOrderTick = now + (result.Status == SafeRouteCA.Status.Deferred ? 1 : TankSneakPickIntervalTicks);
					return;
				}

				via = next;
				homeBudget.Accepted(now);
				homeMover = mover.ActorID;
				route.Add(from);
				RaidWaypoints(route, result.Path);
				legIndex = 1;
				SendLeg(now, ctx, mover);
			}

			void SharedHunt(int now, IPressureContext ctx, Actor leader)
			{
#if CAMEO_DEV_LOGGING
				using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("raid_hunt");
#endif
				if (now < nextOrderTick)
					return;

				if (now - huntStart <= m.Info.TankSneakHuntTicks &&
					m.RaidSharedTargetResolve(targetId, out var seen) == RaidSharedTargetStatus.Visible)
				{
					var site = new PressureSite(targetId, seen.Location, now, default);
					var reach = SharedWeaponReach(site, Held());
					var goal = m.World.Map.CenterOfCell(site.Location);
					var origin = m.World.Map.CenterOfCell(committedSite);
					if (reach > 0 && SharedSiteAllowed(site, bar))
					{
						var members = Held();
						foreach (var member in members)
						{
							var memberReach = SharedWeaponReach(site, members, member);
							if (!InFiringRing((member.CenterPosition - goal).HorizontalLengthSquared, memberReach))
								continue;

							nextOrderTick = now + TankSneakPickIntervalTicks;
							ctx.Move(Id, ids, leader.Location, true);
							return;
						}

						if (InFiringRing((goal - origin).HorizontalLengthSquared, reach, true))
						{
							var result = FindSharedRaidRoute(now, leader, site.Location, reach, true, false);
							SharedRaidRow("follow", site.ActorId, result, now);
							if (result.Status == SafeRouteCA.Status.Deferred)
								return;

							if (result.Status == SafeRouteCA.Status.Found)
							{
								destination = site.Location;
								sharedFollow = true;
								SetSharedRoute(now, ctx, leader, result.Path);
								return;
							}
						}
					}
				}

				StartSharedHuntExit(now, ctx, leader);
			}

			void StartSharedHuntExit(int now, IPressureContext ctx, Actor leader)
			{
				if (anchorMoves >= 3 || !QuietAnchor(leader, destination, out anchor))
					Return(now, ctx, leader, "hunt_home");
				else
					StartCheckedSharedEscape(now, ctx);
			}

			void StartCheckedSharedEscape(int now, IPressureContext ctx)
			{
				waitTick = -1;
				escapeTick = now;
				anchorMoves++;
				sharedEscapeAsked = false;
				sharedEscapePath = null;
				sharedEscapeLeg = 0;
				ctx.Move(Id, ids, anchor, false);
			}

			void FollowSharedEscape(int now, IPressureContext ctx, Actor leader)
			{
				if (!sharedEscapeAsked)
				{
					var result = FindSharedRaidRoute(now, leader, anchor, WDist.FromCells(2).Length, false, false);
					SharedRaidRow("escape_swap", targetId, result, now);
					if (result.Status == SafeRouteCA.Status.Deferred)
						return;

					sharedEscapeAsked = true;
					if (result.Status != SafeRouteCA.Status.Found)
						return;

					sharedEscapePath = result.Path;
					sharedEscapeLeg = sharedEscapePath.Count > 1 ? 1 : 0;
				}
				else if (sharedEscapePath == null || (leader.Location - sharedEscapePath[sharedEscapeLeg]).LengthSquared >
					(long)Math.Max(2, m.Info.TankSneakArriveCells) * Math.Max(2, m.Info.TankSneakArriveCells) || ++sharedEscapeLeg >= sharedEscapePath.Count)
				{
					if (sharedEscapePath != null && sharedEscapeLeg >= sharedEscapePath.Count)
						sharedEscapePath = null;
					return;
				}

				ctx.Move(Id, ids, sharedEscapePath[sharedEscapeLeg], false);
			}

			[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
			void SharedRaidRow(string phase, uint site, SafeRouteCA.Result result, int now)
			{
#if CAMEO_DEV_LOGGING
				var row = m.PressureLine("sneak_route", phase, Id, true);
				if (row != null)
					m.CommitPressure(row.Long("target", site).Long("previous", targetId)
						.Int("route_cells", result.Path.Count).Int("searched_cells", result.Cells)
						.Int("attempts", sharedTried.Count).Int("wait_age", sharedWaitStart < 0 ? -1 : now - sharedWaitStart)
						.Str("answer", result.Status.ToString()).Int("via", via).Int("ring", corridor.Count).Bool("cut", planCut));
#endif
			}
		}
	}
}
