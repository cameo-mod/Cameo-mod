#region Copyright & License Information
/*
 * Copyright 2021-2025 The OpenHV Developers (see AUTHORS)
 * This file is part of OpenHV, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Put this on the Player actor. Manages crate collection.")]
	public class CratePickupBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Actor types that should not start hunting for Crates.")]
		public readonly FrozenSet<string> ExcludedUnitTypes = FrozenSet<string>.Empty;

		[Desc("Only these actor types should start hunting for Crates.")]
		public readonly FrozenSet<string> IncludedUnitTypes = FrozenSet<string>.Empty;

		[Desc("Interval (in ticks) between giving out orders to idle units.")]
		public readonly int ScanForCratesInterval = 50;

		[Desc("Only move this far away from base. Disabled if set to zero.")]
		public readonly int MaxProximityRadius = 0;

		[Desc("Avoid enemy actors nearby when searching for Crates. Should be somewhere near the max weapon range.")]
		public readonly WDist EnemyAvoidanceRadius = WDist.FromCells(8);

		[Desc("Should visibility (Shroud, Fog, Cloak, etc) be considered when searching for Crates?")]
		public readonly bool CheckTargetsForVisibility = true;

		[Desc("FOG-ENGCRATE-01: genericbot crates are those seen now or remembered in the frozen layer, whatever CheckTargetsForVisibility says. Gated by SwitchCondition. Row fog_engcrate.")]
		public readonly bool FogEngCrate = false;

		[Desc("LC2 (AI_REVIEW_FRANSOTTO P1b): a crate stays reserved for its collector at most this many ticks.",
			"-1 = never released (the old behaviour: a crate whose collector died or gave up stayed reserved forever).")]
		public readonly int ReservationTimeoutTicks = 1500;

		[Desc("LC2: the reservation is released when its collector has been idle this long after the order",
			"(the Move lost to another module, or the collector gave up).")]
		public readonly int CollectorIdleGraceTicks = 100;

		[Desc("CRATE-RESERVE-01: the genericbot switch for the reserve rule below (classic keeps the old crate pickup).")]
		public readonly BooleanExpression SwitchCondition = null;

		[Desc("UBA-HARV-01 (switch, default off): a harvester-trait unit is never a crate runner or an escort, in the hunt and the escort path alike (EligibleUnits).",
			"Harvesting is its job; a crate lease on it blocks the Harvest lane. Armed for generic bots in ai.yaml.")]
		public readonly bool ExcludeHarvesters = false;

		[Desc("CRATE-RESERVE-01 (USER rule): crates within ReserveYardRadiusCells of any own or allied construction yard are left alone while the bot has a yard or an MCV; other crates go to a",
			"cheap nearby idle unit away from known enemy threat; with no yard and no MCV every crate is hunted by all idle units, safest first. Gated by SwitchCondition; row crate_reserve_mcv.")]
		public readonly bool CrateReserveMcv = false;

		[Desc("CRATE-RESERVE-01: reserve radius around each own or allied construction yard, in cells.")]
		public readonly int ReserveYardRadiusCells = 25;

		[Desc("CRATE-RESERVE-01: scan interval while the bot has no yard and no MCV and is hunting every crate.")]
		public readonly int HuntScanInterval = 50;

		[Desc("CRATE-RESERVE-01: the collector is the cheapest of this many nearest idle units.")]
		public readonly int CollectorCandidates = 3;

		[Desc("CRATE-RESERVE-01: an escorting unit that falls farther than this many cells behind the MCV is ordered back to it.")]
		public readonly int EscortRadiusCells = 4;

		[Desc("CRATE-RESERVE-01: spare hunters search unexplored cells on a grid of this many cells, each to a different one.")]
		public readonly int ExploreGridCells = 10;

		[Desc("CRATE-RESERVE-01: how often the crate memory is refreshed from what the bot sees.")]
		public readonly int CrateMemoryScanTicks = 50;

		[Desc("CRATE-RESERVE-01: a remembered crate that has not been seen again is forgotten after this many ticks.")]
		public readonly int CrateMemoryTicks = 9000;

		[Desc("PERF-PLAYTEST-01 slice 2 (row crate_path_field, default off): the path search's enemy cost comes from a field built once per tick (CrateThreatField),",
			"not from an area query per expanded node, and a scan computes at most PathsPerScan paths; the rest wait for the next bot tick. Gated by SwitchCondition.",
			"Off = the per-node query and no cap, unchanged.")]
		public readonly bool PathField = false;

		[Desc("PERF-PLAYTEST-01 slice 2: paths one crate scan may compute while PathField is on. 0 or less = no cap.")]
		public readonly int PathsPerScan = 2;

		[Desc("ChatGPT S6 F2 (row crate_safe_route, default off): the collector walks the threat-cost path it was checked with, as Move waypoints along that path",
			"(every SafeRouteWaypointSpacing cells, at most MaxSafeRouteWaypoints), then the crate cell. Off = one Move to the crate cell on the default path. Gated by SwitchCondition.")]
		public readonly bool FollowSafeRoute = false;

		[Desc("ChatGPT S6 F2: cells between two waypoints of the safe crate route (at least 1; widened when the route would need more than MaxSafeRouteWaypoints).")]
		public readonly int SafeRouteWaypointSpacing = 5;

		public override object Create(ActorInitializer init) { return new CratePickupBotModule(init.Self, this); }
	}

	public class CratePickupBotModule : ConditionalTrait<CratePickupBotModuleInfo>, IBotTick
	{
		readonly World world;
		readonly OpenRA.Player player;
		readonly int maxProximity;

		CrateSpawner crateSpawner;

		BotCooldown scanForCratesCooldown;

		// CRATE-RESERVE-01
		bool switchesActive;
		AblationLatch ablateReserve;
		AblationLatch ablateFogEngCrate; // FOG-ENGCRATE-01 hook fog_engcrate
		bool FogOn => Info.FogEngCrate && switchesActive && !ablateFogEngCrate.Off(player, AblationIds.FogEngCrate);
		readonly HashSet<CPos> reservedCrateCells = [];
		bool ReserveOn => Info.CrateReserveMcv && switchesActive && !ablateReserve.Off(player, AblationIds.CrateReserveMcv);

		// PERF-PLAYTEST-01 slice 2 (row crate_path_field).
		AblationLatch ablatePathField;
		bool PathFieldOn => Info.PathField && switchesActive && !ablatePathField.Off(player, AblationIds.CratePathField);
		readonly CrateThreatField threatField = new();
		readonly Dictionary<CPos, int> threatMemo = [];
		int threatTick = -1;
		int pathsLeft;
		bool pathCapHit;

		// ChatGPT S6 F2 (row crate_safe_route).
		AblationLatch ablateSafeRoute;
		bool SafeRouteOn => Info.FollowSafeRoute && switchesActive && !ablateSafeRoute.Off(player, AblationIds.CrateSafeRoute);

		// UBA-HARV-01: the switch is live only when the bot's switches are active (a classic bot keeps the old rule).
		bool ExcludeHarvestersOn => Info.ExcludeHarvesters && switchesActive;
		const int MaxSafeRouteWaypoints = 16;

		// Paths a capped round already searched, per collector, locomotor and destination (S6 F2): a resumed scan goes on with the others, so unreachable crates
		// cannot hold every tick, and a collector that could not reach a crate does not block another collector (another locomotor) from trying it.
		readonly HashSet<(uint Collector, string Locomotor, CPos Cell)> triedPaths = [];

		static (uint, string, CPos) PathKey(Actor collector, CPos cell) =>
			(collector.ActorID, collector.Info.TraitInfoOrDefault<MobileInfo>()?.Locomotor ?? "", cell);

		// LC2: crate -> (collector, tick ordered). Released by ReservationStale; the old List<Actor> was never cleared.
		readonly Dictionary<Actor, (Actor Collector, int Tick)> reservations = [];

		public CratePickupBotModule(Actor self, CratePickupBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;

			maxProximity = Info.MaxProximityRadius > 0 ? info.MaxProximityRadius : world.Map.Grid.MaximumTileSearchRange;
			switchesActive = info.SwitchCondition == null;
		}

		public override IEnumerable<VariableObserver> GetVariableObservers()
		{
			foreach (var observer in base.GetVariableObservers())
				yield return observer;

			if (Info.SwitchCondition != null)
				yield return new VariableObserver(SwitchConditionChanged, Info.SwitchCondition.Variables);
		}

		void SwitchConditionChanged(Actor self, IReadOnlyDictionary<string, int> conditions)
		{
			switchesActive = Info.SwitchCondition.Evaluate(conditions);
		}

		protected override void Created(Actor self)
		{
			crateSpawner = self.Owner.World.WorldActor.TraitOrDefault<CrateSpawner>();
		}

		protected override void TraitEnabled(Actor self)
		{
			scanForCratesCooldown.Start(world.WorldTick, Info.ScanForCratesInterval);
		}

		void IBotTick.BotTick(IBot bot)
		{
			var clock = BotVisitClock.Of(bot);
			if (crateSpawner == null || !crateSpawner.IsTraitEnabled())
			{
				scanForCratesCooldown.Freeze(clock.Elapsed);
				return;
			}

			if (ReserveOn)
				UpdateCrateMemory();

			if (!scanForCratesCooldown.Ready(clock.VisitTick))
				return;

			BeginPathBudget();
			if (ReserveOn && TryReservedScan(bot, clock))
				return;

			scanForCratesCooldown.Start(clock.VisitTick, Info.ScanForCratesInterval);

			ReleaseStaleReservations();

			var crates = world.ActorsHavingTrait<Crate>().ToList();
			if (crates.Count < 1)
				return;

			if (FogOn || Info.CheckTargetsForVisibility)
				crates.RemoveAll(c => !(FogOn ? FogEngCrateGate.Admits(player, c) : c.CanBeViewedByPlayer(player)));

			// LC1: an idle unit may still belong to a scout, a beacon response or a capture — never take a claimed one.
			var leases = BotUnitLeases.Of(player);
			var idleUnits = world.ActorsHavingTrait<Mobile>().Where(a => a.Owner == player && a.IsInWorld && a.IsIdle
				&& (Info.IncludedUnitTypes.Contains(a.Info.Name) || (Info.IncludedUnitTypes.Count < 1 && !Info.ExcludedUnitTypes.Contains(a.Info.Name)))
				&& !BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner)).ToList();

			if (idleUnits.Count < 1)
				return;

			foreach (var crate in crates)
			{
				if (reservations.ContainsKey(crate))
					continue;

				if (!crate.IsAtGroundLevel())
					continue;

				// Slice 2 + S6 F2: the nearest collector that has not searched this crate in this round (uncapped = every idle unit, as before).
				var crateCollector = (pathsLeft == int.MaxValue ? idleUnits : idleUnits.Where(u => !Tried(u, crate.Location))).ClosestToIgnoringPath(crate);
				if (crateCollector == null)
					continue;

				if ((crate.Location - crateCollector.Location).Length > maxProximity)
					continue;

				// The cap is reached = the crates left wait for the next bot tick.
				if (!TakePath(crateCollector, crate.Location))
					break;

				idleUnits.Remove(crateCollector);

				var target = PathToNextCrate(crateCollector, crate, out var route);
				if (target.Type == TargetType.Invalid)
					continue;

				if (!BotUnitLeases.TryClaim(leases, crateCollector, LeaseOwner, BotLeasePurpose.Crate,
					LeaseTicks(Info.ReservationTimeoutTicks)))
					continue;

				var cell = world.Map.CellContaining(target.CenterPosition);
				OpenRA.Mods.CA.AIUtils.BotDebug($"{bot.Player}: Ordering {crateCollector} to {cell} for Crate pick up.");
				QueueCrateMove(bot, crateCollector, target, route);
				reservations[crate] = (crateCollector, world.WorldTick);
			}

			ResumeIfCapped(clock);
		}

		// PERF-PLAYTEST-01 slice 2: the path budget of one scan. Off = no cap. A round of scans ends with the first scan the cap did not stop.
		void BeginPathBudget()
		{
			if (!pathCapHit)
				triedPaths.Clear();

			pathsLeft = PathFieldOn && Info.PathsPerScan > 0 ? Info.PathsPerScan : int.MaxValue;
			pathCapHit = false;
		}

		bool Tried(Actor collector, CPos cell) => pathsLeft != int.MaxValue && triedPaths.Contains(PathKey(collector, cell));

		bool TakePath(Actor collector, CPos cell)
		{
			if (pathsLeft == int.MaxValue)
				return true;

			if (pathsLeft <= 0)
			{
				pathCapHit = true;
				return false;
			}

			pathsLeft--;
			triedPaths.Add(PathKey(collector, cell));
			return true;
		}

		// S6 F2: the executed move follows the checked path. Row on: queued Move waypoints along the threat-cost path (SafeRouteWaypoints walks the
		// target-first engine path from its source end), then the crate cell. The caller claimed the crate lease before this; the orders go through
		// bot.QueueOrder like every other crate order. Row off or no path: one Move to the crate cell, as before.
		void QueueCrateMove(IBot bot, Actor collector, Target target, List<CPos> path)
		{
			NoteCrateOrdered(collector);
			if (SafeRouteOn && path != null && path.Count > 1)
				foreach (var waypoint in SafeRouteWaypoints(path, Info.SafeRouteWaypointSpacing, MaxSafeRouteWaypoints))
					bot.QueueOrder(new Order("Move", collector, Target.FromCell(world, waypoint), true));

			bot.QueueOrder(new Order("Move", collector, target, true));
		}

		/// <summary>
		/// S6 F2: waypoints along an engine path (target first, as FindPathToTargetCell returns it): every `spacing`-th cell from the source side, never the
		/// target cell itself (the final Move goes there), at most `maxWaypoints` (the spacing widens to fit). Free of world state so it can be tested.
		/// </summary>
		public static List<CPos> SafeRouteWaypoints(IReadOnlyList<CPos> enginePath, int spacing, int maxWaypoints)
		{
			var result = new List<CPos>();
			if (enginePath == null || enginePath.Count < 2)
				return result;

			var target = enginePath[0];
			var max = Math.Max(1, maxWaypoints);
			var step = Math.Max(Math.Max(1, spacing), (enginePath.Count + max - 1) / max);

			// Index enginePath.Count - 1 is the source side; walk toward index 0 (the target).
			for (var i = enginePath.Count - 1 - step; i > 0 && result.Count < max; i -= step)
				if (enginePath[i] != target)
					result.Add(enginePath[i]);

			return result;
		}

		// A scan stopped by the cap goes on in the next bot tick instead of waiting the whole scan interval.
		void ResumeIfCapped((int VisitTick, int Elapsed, bool InVisit) clock)
		{
			if (pathCapHit)
				scanForCratesCooldown.Start(clock.VisitTick, 1);
		}

		// The old per-node enemy term, from a field built at most once per tick and memoised per cell. Nothing moves inside a tick, so it equals the per-node query.
		int ThreatCost(CPos location)
		{
			var now = world.WorldTick;
			if (threatTick != now)
			{
				threatTick = now;
				threatMemo.Clear();
				threatField.Reset(Info.EnemyAvoidanceRadius);
				foreach (var u in world.ActorsHavingTrait<IOccupySpace>())
				{
					if (SquadManagerBotModuleCA.DisguiseFools(u, player.PlayerActor))
						continue;

					if (u.IsInWorld && !u.IsDead && player.RelationshipWith(u.Owner) == PlayerRelationship.Enemy && u.CanBeViewedByPlayer(player))
						threatField.Add(u.CenterPosition);
				}
			}

			if (!threatMemo.TryGetValue(location, out var cost))
				threatMemo[location] = cost = threatField.Cost(world.Map.CenterOfCell(location));

			return cost;
		}

		const string LeaseOwner = nameof(CratePickupBotModule);

		/// <summary>
		/// CONSOLIDATE-FINISH L2-C-a (Fable DELTA_01 G2): the registry reads a duration <= 0 as "until released", so a non-positive ReservationTimeoutTicks (-1 = "never released"
		/// for the reservation timer) would make an immortal lease on a hunter. Every Crate lease length goes through this: positive, never the raw yaml value.
		/// </summary>
		public static int LeaseTicks(int reservationTimeoutTicks) => reservationTimeoutTicks > 0 ? reservationTimeoutTicks : DefaultLeaseTicks;

		/// <summary>Safety fallback of <see cref="LeaseTicks"/> (the code default of ReservationTimeoutTicks).</summary>
		public const int DefaultLeaseTicks = 1500;

		/// <summary>The escort order's lease: two escort scan periods (computed), so a stagger-late scan does not flap the unit between Crate and Squad. Always positive.</summary>
		public static int EscortLeaseTicks(int scanForCratesInterval, int huntScanInterval) => 2 * Math.Max(1, Math.Min(scanForCratesInterval, huntScanInterval));

		// CRATE-RESERVE-01: the crate memory. A crate is remembered when the bot player sees it (shared allied vision is part of the player's shroud) and forgotten when its cell is seen
		// again without a crate (picked up by anyone) or after CrateMemoryTicks. Every mode of the reserve rule works from this set only: the bot plays fair: only crates it can see enter the memory, a hidden or fogged crate is never used.
		readonly Dictionary<CPos, int> crateMemory = [];
		readonly Dictionary<CPos, (Actor Collector, int Tick)> cellReservations = [];
		int nextMemoryTick;

		void UpdateCrateMemory()
		{
			var now = world.WorldTick;
			if (now < nextMemoryTick)
				return;

			nextMemoryTick = now + Math.Max(1, Info.CrateMemoryScanTicks);
			var present = new HashSet<CPos>();
			foreach (var crate in world.ActorsHavingTrait<Crate>())
			{
				if (!crate.IsInWorld || !crate.IsAtGroundLevel())
					continue;

				// Only a crate the bot (or an ally, through the shared shroud) can see counts: a hidden or fogged crate changes nothing.
				if (!crate.CanBeViewedByPlayer(player))
					continue;

				present.Add(crate.Location);
				crateMemory[crate.Location] = now;
			}

			foreach (var (cell, seen) in crateMemory.ToList())
				if ((player.Shroud.IsVisible(cell) && !present.Contains(cell)) || now - seen > Info.CrateMemoryTicks)
					crateMemory.Remove(cell);
		}

		void ReleaseStaleCellReservations()
		{
			if (cellReservations.Count == 0)
				return;

			var tick = world.WorldTick;
			var leases = BotUnitLeases.Of(player);
			foreach (var cell in cellReservations.Keys.ToList())
			{
				var (collector, ordered) = cellReservations[cell];
				var collectorGone = collector.IsDead || !collector.IsInWorld || collector.Owner != player;
				if (ReservationStale(!crateMemory.ContainsKey(cell), collectorGone, !collectorGone && collector.IsIdle,
					tick - ordered, Info.CollectorIdleGraceTicks, Info.ReservationTimeoutTicks))
				{
					cellReservations.Remove(cell);
					BotMissionLease.EndExact(leases, collector, LeaseOwner, BotLeasePurpose.Crate);
				}
			}
		}

		// CRATE-RESERVE-01: the reserve-aware scan. False = no MCV module here, the old scan runs.
		bool TryReservedScan(IBot bot, (int VisitTick, int Elapsed, bool InVisit) clock)
		{
			var mcvInfo = player.PlayerActor.TraitsImplementing<McvExpansionManagerBotModule>().FirstEnabledTraitOrDefault()?.Info;
			if (mcvInfo == null || mcvInfo.ConstructionYardTypes.Count == 0)
				return false;

			var mcvTypes = mcvInfo.ConstructionMcvTypes.Count > 0 ? mcvInfo.ConstructionMcvTypes : mcvInfo.McvTypes;
			var yardCells = new List<CPos>();
			var ownYards = 0;
			foreach (var a in world.ActorsHavingTrait<Building>())
			{
				if (a.IsDead || !mcvInfo.ConstructionYardTypes.Contains(a.Info.Name))
					continue;

				if (a.Owner == player)
					ownYards++;
				else if (player.RelationshipWith(a.Owner) != PlayerRelationship.Ally)
					continue;

				yardCells.Add(a.Location);
			}

			var ownMcvs = world.ActorsHavingTrait<Transforms>().Where(a => a.Owner == player && !a.IsDead && a.IsInWorld && mcvTypes.Contains(a.Info.Name)).ToList();
			var mode = CrateReserveCA.ModeFor(ownYards, ownMcvs.Count);
			var needMcv = mode == CrateMode.Hunt;

			scanForCratesCooldown.Start(clock.VisitTick, mode != CrateMode.Normal ? Math.Min(Info.ScanForCratesInterval, Info.HuntScanInterval) : Info.ScanForCratesInterval);
			ReleaseStaleCellReservations();
			reservedCrateCells.Clear();
			var leases = BotUnitLeases.Of(player);

			// L2-C-b: with a yard standing the hunt is over; a spare hunter's lease (it has no reservation record) would hold the unit for up to 1500 ticks and the squad door refuses it.
			if (mode == CrateMode.Normal)
				ReleaseUnrecordedHunters(leases);

			// The moment an MCV exists the hunt stops: every unit falls back and escorts it until it deploys.
			if (mode == CrateMode.Escort)
			{
				EscortMcv(bot, leases, ownMcvs[0], mcvTypes);
				return true;
			}

			var candidates = new List<(CPos Cell, bool Threatened)>();
			foreach (var cell in crateMemory.Keys)
			{
				// TODO(learned knob crate.reserve_radius, prior 25, clamp 15..40): wire through the LA02 seam in one integration commit when LA02 lands on the train.
				var reserved = yardCells.Any(y => CrateReserveCA.Reserved((cell - y).Length, FogEngCrateGate.ClampReserveRadius(Info.ReserveYardRadiusCells)));
				if (reserved)
					reservedCrateCells.Add(cell);

				var threatened = world.FindActorsInCircle(world.Map.CenterOfCell(cell), Info.EnemyAvoidanceRadius)
					.Where(u => !SquadManagerBotModuleCA.DisguiseFools(u, player.PlayerActor))
					.Any(u => !u.IsDead && u.CanBeViewedByPlayer(player) && player.RelationshipWith(u.Owner) == PlayerRelationship.Enemy && u.Info.HasTraitInfo<AttackBaseInfo>());
				if (!cellReservations.ContainsKey(cell) && CrateReserveCA.Eligible(needMcv, reserved, threatened))
					candidates.Add((cell, threatened));
			}

			var idleUnits = EligibleUnits(leases).Where(a => a.IsIdle).ToList();
			if (idleUnits.Count == 0)
				return true;

			if (!needMcv)
			{
				// One cheap collector per remembered crate, nearest first; reserved and threatened crates never reach here.
				foreach (var (cell, _) in candidates.OrderBy(c => idleUnits.Count == 0 ? 0 : idleUnits.Min(u => (u.Location - c.Cell).LengthSquared)))
				{
					if (idleUnits.Count == 0)
						break;

					// S6 F2: a collector that already searched this crate in this round is not asked again; the next cheap one may (uncapped = all, as before).
					var collector = CheapCollector(pathsLeft == int.MaxValue ? idleUnits : idleUnits.Where(u => !Tried(u, cell)).ToList(), cell);
					if (collector != null && (cell - collector.Location).Length <= maxProximity)
					{
						idleUnits.Remove(collector);
						SendToCrate(bot, leases, collector, cell);
					}
				}

				ResumeIfCapped(clock);
				return true;
			}

			// No yard and no MCV: ONE unit per remembered crate, distinct crates, the nearest unit to each (cheapest first on ties); safe crates before threatened ones.
			var units = idleUnits.OrderBy(UnitCost).ToList();
			foreach (var group in new[] { candidates.Where(c => !c.Threatened).ToList(), candidates.Where(c => c.Threatened).ToList() })
			{
				if (units.Count == 0 || group.Count == 0)
					continue;

				var pairs = CrateReserveCA.AssignDistinct(units.Select(u => (u.Location.X, u.Location.Y)).ToList(), group.Select(c => (c.Cell.X, c.Cell.Y)).ToList());
				var used = new HashSet<Actor>();
				var retry = new List<CPos>();
				foreach (var (ui, ti) in pairs)
				{
					if ((group[ti].Cell - units[ui].Location).Length > maxProximity)
						continue;

					// S6 F2: the paired unit already searched this crate in this round; another unit may try it below.
					if (Tried(units[ui], group[ti].Cell))
					{
						retry.Add(group[ti].Cell);
						continue;
					}

					if (SendToCrate(bot, leases, units[ui], group[ti].Cell))
						used.Add(units[ui]);
				}

				units.RemoveAll(u => used.Contains(u));

				// S6 F2: one unsuitable unit does not block a crate for a suitable one: the cheapest, then nearest, unit that has not searched it yet.
				foreach (var cell in retry)
				{
					var alt = units.Where(u => !Tried(u, cell) && (cell - u.Location).Length <= maxProximity)
						.OrderBy(UnitCost).ThenBy(u => (u.Location - cell).LengthSquared).FirstOrDefault();
					if (alt != null && SendToCrate(bot, leases, alt, cell))
						units.Remove(alt);
				}
			}

			// Slice 2: a scan stopped by the cap sends no spare hunters yet; the units it did not reach may still get a crate in the next bot tick.
			if (pathCapHit)
			{
				ResumeIfCapped(clock);
				return true;
			}

			// Spare units search unexplored (then fogged) areas for more crates, each to a different place.
			if (units.Count > 0)
			{
				var cells = SearchCells(units.Count);
				var pairs = CrateReserveCA.AssignDistinct(units.Select(u => (u.Location.X, u.Location.Y)).ToList(), cells.Select(c => (c.X, c.Y)).ToList());
				foreach (var (ui, ti) in pairs)
					if (BotUnitLeases.TryClaim(leases, units[ui], LeaseOwner, BotLeasePurpose.Crate, LeaseTicks(Info.ReservationTimeoutTicks)))
					{
						NoteCrateOrdered(units[ui]);
						bot.QueueOrder(new Order("Move", units[ui], Target.FromCell(world, cells[ti]), false));
					}
			}

			return true;
		}

		readonly HashSet<Actor> recordedCollectors = [];

		// Units this module queued a Crate order for, and the tick of the last one: the only units that can hold a record-less Crate lease (L2-C-b reads this, not the world).
		readonly Dictionary<Actor, int> crateOrdered = [];
		readonly List<Actor> settledOrdered = [];

		void NoteCrateOrdered(Actor unit) => crateOrdered[unit] = world.WorldTick;

		/// <summary>
		/// L2-C-b: whether the sweep may end a record-less Crate lease. Only once its last order is older than the settle time, so a Move that is still queued (or deferred by the
		/// action budget) is not left to run after the unit changed hands; the strict gate would refuse it at dispatch (it re-reads the lease, and the order stamps catch a re-claim),
		/// which only loses the order. Pure.
		/// </summary>
		public static bool SweepMayRelease(int now, int lastOrderTick, int settleTicks) => now - lastOrderTick >= settleTicks;

		/// <summary>
		/// L2-C-b (stateless release): a unit whose Crate lease this module holds and that has no record in <c>reservations</c> or <c>cellReservations</c> is a spare hunter or an escort whose
		/// mode ended. Only units this module ordered are visited (no world scan, no LINQ), and only after the settle time (two escort scan periods, 4x the 24-tick drain of a full
		/// queue). The lease is read first (an EndExact on a purpose the unit does not hold counts as a registry miss); another owner's or purpose's lease is left alone.
		/// </summary>
		void ReleaseUnrecordedHunters(IBotUnitLeases leases)
		{
			if (leases == null || crateOrdered.Count == 0)
				return;

			recordedCollectors.Clear();
			foreach (var (collector, _) in reservations.Values)
				recordedCollectors.Add(collector);

			foreach (var (collector, _) in cellReservations.Values)
				recordedCollectors.Add(collector);

			var now = world.WorldTick;
			var settle = EscortLeaseTicks(Info.ScanForCratesInterval, Info.HuntScanInterval);
			settledOrdered.Clear();
			foreach (var (unit, tick) in crateOrdered)
			{
				if (!SweepMayRelease(now, tick, settle))
					continue;

				settledOrdered.Add(unit);
				if (!unit.IsDead && !recordedCollectors.Contains(unit) && leases.LeaseOf(unit) is BotLease held && held.Owner == LeaseOwner && held.Purpose == BotLeasePurpose.Crate)
					BotMissionLease.EndExact(leases, unit, LeaseOwner, BotLeasePurpose.Crate);
			}

			foreach (var unit in settledOrdered)
				crateOrdered.Remove(unit);
		}

		IEnumerable<Actor> EligibleUnits(IBotUnitLeases leases) =>
			world.ActorsHavingTrait<Mobile>().Where(a => a.Owner == player && a.IsInWorld && !a.IsDead
				&& (Info.IncludedUnitTypes.Contains(a.Info.Name) || (Info.IncludedUnitTypes.Count < 1 && !Info.ExcludedUnitTypes.Contains(a.Info.Name)))
				&& UnitAdmitted(ExcludeHarvestersOn, a.Info.HasTraitInfo<HarvesterInfo>(), BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner)));

		static int UnitCost(Actor u) => u.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? int.MaxValue;

		/// <summary>UBA-HARV-01: the one admission rule for a crate runner or an escort. Pure. Another owner's lease always refuses; a harvester is refused while the switch is on. A null registry passes the lease test (no claim is known).</summary>
		public static bool UnitAdmitted(bool excludeHarvesters, bool isHarvester, bool claimedByOther) => !claimedByOther && !(excludeHarvesters && isHarvester);

		bool SendToCrate(IBot bot, IBotUnitLeases leases, Actor collector, CPos cell)
		{
			if (Tried(collector, cell) || !TakePath(collector, cell))
				return false;

			var target = PathToCell(collector, cell, out var route);
			if (target.Type == TargetType.Invalid)
				return false;

			if (!BotUnitLeases.TryClaim(leases, collector, LeaseOwner, BotLeasePurpose.Crate, LeaseTicks(Info.ReservationTimeoutTicks)))
				return false;

			OpenRA.Mods.CA.AIUtils.BotDebug($"{bot.Player}: Ordering {collector} to remembered crate {cell} (reserve rule).");
			QueueCrateMove(bot, collector, target, route);
			cellReservations[cell] = (collector, world.WorldTick);
			return true;
		}

		// Search cells on a coarse grid for the spare hunters (each unit gets a different one): cells never explored first, fogged ones when those do not suffice.
		List<CPos> SearchCells(int wanted)
		{
			var unexplored = new List<CPos>();
			var fogged = new List<CPos>();
			var step = Math.Max(2, Info.ExploreGridCells);
			var map = world.Map;
			for (var y = map.AllCells.TopLeft.Y; y < map.AllCells.BottomRight.Y; y += step)
				for (var x = map.AllCells.TopLeft.X; x < map.AllCells.BottomRight.X; x += step)
				{
					var cell = new CPos(x, y);
					if (!map.Contains(cell) || player.Shroud.IsVisible(cell))
						continue;

					(player.Shroud.IsExplored(cell) ? fogged : unexplored).Add(cell);
				}

			if (unexplored.Count < wanted)
				unexplored.AddRange(fogged);

			return unexplored;
		}

		// The hunt is over: every free unit stays with the MCV (the MCV module picks the safe deploy site and deploys it); a unit that fell behind is ordered back.
		void EscortMcv(IBot bot, IBotUnitLeases leases, Actor mcv, FrozenSet<string> mcvTypes)
		{
			foreach (var (_, (collector, _)) in cellReservations.ToList())
				BotMissionLease.EndExact(leases, collector, LeaseOwner, BotLeasePurpose.Crate);

			cellReservations.Clear();
			// UBA-HARV-01: a harvester is never an escort. A crate lease it still holds from an earlier hunt is ended here, exactly, with no order.
			if (ExcludeHarvestersOn)
				foreach (var h in world.ActorsHavingTrait<Mobile>().Where(a => a.Owner == player && a.IsInWorld && !a.IsDead && a.Info.HasTraitInfo<HarvesterInfo>()
					&& !BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner)).ToList())
					BotMissionLease.EndExact(leases, h, LeaseOwner, BotLeasePurpose.Crate);

			foreach (var unit in EligibleUnits(leases).Where(a => a != mcv && !mcvTypes.Contains(a.Info.Name)))
			{
				// L2-C-a: a unit that needs the order claims a short lease and is ordered only on success; the lease is NOT ended here, it expires. A unit that needs none is released.
				if (CrateReserveCA.NeedsEscortOrder((unit.Location - mcv.Location).Length, Info.EscortRadiusCells))
				{
					if (BotUnitLeases.TryClaim(leases, unit, LeaseOwner, BotLeasePurpose.Crate, EscortLeaseTicks(Info.ScanForCratesInterval, Info.HuntScanInterval)))
					{
						NoteCrateOrdered(unit);
						bot.QueueOrder(new Order("Move", unit, Target.FromCell(world, mcv.Location), false));
					}
				}
				else
					BotMissionLease.EndExact(leases, unit, LeaseOwner, BotLeasePurpose.Crate);
			}
		}

		// The cheapest of the nearest idle units: a cheap, quick runner, not the biggest tank that happens to stand closest.
		Actor CheapCollector(List<Actor> idle, CPos cell) =>
			idle.OrderBy(u => (u.Location - cell).LengthSquared).Take(Math.Max(1, Info.CollectorCandidates))
				.OrderBy(UnitCost).ThenBy(u => (u.Location - cell).LengthSquared).FirstOrDefault();

		/// <summary>LC2: whether a crate reservation must be released. Pure, so tests can drive every case.</summary>
		public static bool ReservationStale(bool crateGone, bool collectorGone, bool collectorIdle, int ageTicks,
			int idleGraceTicks, int timeoutTicks)
		{
			if (crateGone || collectorGone)
				return true;

			if (collectorIdle && ageTicks > idleGraceTicks)
				return true;

			return timeoutTicks >= 0 && ageTicks > timeoutTicks;
		}

		void ReleaseStaleReservations()
		{
			if (reservations.Count == 0)
				return;

			var tick = world.WorldTick;
			var leases = BotUnitLeases.Of(player);
			foreach (var crate in reservations.Keys.ToList())
			{
				var (collector, ordered) = reservations[crate];
				var collectorGone = collector.IsDead || !collector.IsInWorld || collector.Owner != player;
				if (ReservationStale(crate.IsDead || !crate.IsInWorld, collectorGone, !collectorGone && collector.IsIdle,
					tick - ordered, Info.CollectorIdleGraceTicks, Info.ReservationTimeoutTicks))
				{
					reservations.Remove(crate);
					BotMissionLease.EndExact(leases, collector, LeaseOwner, BotLeasePurpose.Crate);
				}
			}
		}

		Target PathToNextCrate(Actor collector, Actor crate, out List<CPos> route) => PathToCell(collector, crate.Location, out route);

		// S6 F2: `route` is the threat-cost path this check found (engine order, target first; never mutated: an empty result is the shared NoPath), so the
		// move can follow it (QueueCrateMove). Null when no path.
		Target PathToCell(Actor collector, CPos crateCell, out List<CPos> route)
		{
			route = null;
			var mobile = collector.Trait<Mobile>();

			// Slice 2 (row crate_path_field): the same cost from the per-tick field.
			if (PathFieldOn)
			{
#if CAMEO_DEV_LOGGING
				var fieldRouteStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
				var fieldPath = mobile.PathFinder.FindPathToTargetCell(
					collector, [collector.Location], crateCell, BlockedByActor.Stationary,
					location => ThreatCost(location)
					+ (reservedCrateCells.Count > 0 && location != crateCell && reservedCrateCells.Contains(location) ? 10000 : 0));
#if CAMEO_DEV_LOGGING
				OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(collector.Owner, "crate_field", fieldRouteStart);
#endif

				if (fieldPath.Count == 0)
					return Target.Invalid;

				route = fieldPath;
				return Target.FromCell(world, crateCell);
			}

#if CAMEO_DEV_LOGGING
			var routeStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var path = mobile.PathFinder.FindPathToTargetCell(
				collector, [collector.Location], crateCell, BlockedByActor.Stationary,
				location => world.FindActorsInCircle(world.Map.CenterOfCell(location), Info.EnemyAvoidanceRadius)
					.Where(u => !u.IsDead && u.CanBeViewedByPlayer(collector.Owner)
						&& collector.Owner.RelationshipWith(u.Owner) == PlayerRelationship.Enemy)
					.Where(u => !SquadManagerBotModuleCA.DisguiseFools(u, collector.Owner.PlayerActor))
					.Sum(u => Math.Max(WDist.Zero.Length, Info.EnemyAvoidanceRadius.Length - (world.Map.CenterOfCell(location) - u.CenterPosition).Length))
				// CRATE-RESERVE-01: avoid stepping on a reserved crate on the way (a unit entering a crate cell collects it).
				+ (reservedCrateCells.Count > 0 && location != crateCell && reservedCrateCells.Contains(location) ? 10000 : 0));
#if CAMEO_DEV_LOGGING
			OpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(collector.Owner, "crate_local", routeStart);
#endif

			if (path.Count == 0)
				return Target.Invalid;

			route = path;

			// Don't use the actor to avoid invalid targets when the Crate disappears midway.
			return Target.FromCell(world, crateCell);
		}
	}
}
