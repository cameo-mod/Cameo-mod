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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-PLAYTEST-01 slice 2 (row crate_path_field, Leader GO 12-08 on e5057ece2): the crate path search takes its enemy cost from a per-tick field
	// instead of an area query per expanded node, and a scan computes at most PathsPerScan paths. Pins: the field equals the old per-node formula; the switch is
	// off in code, armed once in the genericbot yaml and has its own row; off = the old lambda, untouched.
	[TestFixture]
	public sealed class PerfPlaytest01CrateTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Module() => Source("mods/Cameo/Traits/BotModules/CratePickupBotModule.cs");

		// The old per-node term (CratePickupBotModule.PathToCell): FindActorsInCircle = box, then horizontal circle; each enemy adds max(0, r - full distance).
		static int OldCost(WPos center, List<WPos> enemies, WDist r)
		{
			var sum = 0;
			foreach (var e in enemies)
			{
				if (Math.Abs(e.X - center.X) > r.Length || Math.Abs(e.Y - center.Y) > r.Length)
					continue;

				if ((e - center).HorizontalLengthSquared > r.LengthSquared)
					continue;

				sum += Math.Max(WDist.Zero.Length, r.Length - (center - e).Length);
			}

			return sum;
		}

		[Test]
		public void TheFieldGivesTheOldPerNodeCostEverywhere()
		{
			var rng = new Random(1208);
			var field = new CrateThreatField();
			foreach (var radius in new[] { 0, 1, 512, 1024, 5000, 8192, 12345 })
			{
				for (var round = 0; round < 40; round++)
				{
					var r = new WDist(radius);
					var enemies = new List<WPos>();
					field.Reset(r);
					var n = rng.Next(0, 120);
					for (var i = 0; i < n; i++)
					{
						// Negative coordinates and heights too: the bins must round toward minus infinity, and the distance is the full length.
						var e = new WPos(rng.Next(-40000, 80000), rng.Next(-40000, 80000), rng.Next(0, 3) * 512);
						enemies.Add(e);
						field.Add(e);
					}

					Assert.That(field.Count, Is.EqualTo(n));
					for (var k = 0; k < 200; k++)
					{
						// Half the probes near an enemy, so most of them have something in range.
						var c = n > 0 && k % 2 == 0
							? enemies[rng.Next(n)] + new WVec(rng.Next(-radius - 2, radius + 3), rng.Next(-radius - 2, radius + 3), 0)
							: new WPos(rng.Next(-45000, 85000), rng.Next(-45000, 85000), 0);
						Assert.That(field.Cost(c), Is.EqualTo(OldCost(c, enemies, r)), $"radius={radius} round={round} probe={k}");
					}
				}
			}
		}

		[Test]
		public void AResetFieldForgetsTheOldEnemiesAndTakesTheNewRadius()
		{
			var field = new CrateThreatField();
			field.Reset(new WDist(8192));
			field.Add(new WPos(1000, 1000, 0));
			Assert.That(field.Cost(new WPos(1000, 1000, 0)), Is.EqualTo(8192));

			field.Reset(new WDist(4096));
			Assert.That(field.Count, Is.EqualTo(0));
			Assert.That(field.Cost(new WPos(1000, 1000, 0)), Is.EqualTo(0));

			field.Add(new WPos(-3000, -3000, 0));
			Assert.That(field.Cost(new WPos(-3000, -1000, 0)), Is.EqualTo(4096 - 2000));
			Assert.That(field.Cost(new WPos(-3000, 1097, 0)), Is.EqualTo(0), "just outside the new radius");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedOnceForGenericbotAndHasItsOwnRow()
		{
			Assert.That(AblationIds.CratePathField, Is.EqualTo("crate_path_field"));
			var info = Activator.CreateInstance(typeof(CratePickupBotModuleInfo));
			Assert.That(typeof(CratePickupBotModuleInfo).GetField("PathField").GetValue(info), Is.EqualTo(false));
			Assert.That(typeof(CratePickupBotModuleInfo).GetField("PathsPerScan").GetValue(info), Is.EqualTo(2));

			var m = Module();
			Assert.That(m, Does.Contain("bool PathFieldOn => Info.PathField && switchesActive && !ablatePathField.Off(player, AblationIds.CratePathField);"));

			var y = Source("packaging/ai.yaml");
			var block = y.IndexOf("\n\tCratePickupBotModule:\n", StringComparison.Ordinal);
			Assert.That(block, Is.GreaterThan(0));

			// The block ends at the next line indented by one tab only (the next trait).
			var end = block + 1;
			do
				end = y.IndexOf("\n\t", end + 1, StringComparison.Ordinal);
			while (end >= 0 && end + 2 < y.Length && y[end + 2] == '\t');
			var crate = y.Substring(block, (end < 0 ? y.Length : end) - block);
			Assert.That(crate, Does.Contain("\t\tSwitchCondition: genericbot\n"), "classic bots keep the old search");
			Assert.That(crate, Does.Contain("\t\tPathField: true\n"));
			Assert.That(y.Split("PathField: true").Length - 1, Is.EqualTo(1), "armed once");
		}

		[Test]
		public void OffIsTheOldSearchAndOnIsTheSameCostFromTheField()
		{
			var m = Module();

			// Off: the old per-node query, as it was.
			Assert.That(m, Does.Contain("location => world.FindActorsInCircle(world.Map.CenterOfCell(location), Info.EnemyAvoidanceRadius)\n" +
				"\t\t\t\t\t.Where(u => !u.IsDead && u.CanBeViewedByPlayer(collector.Owner)\n" +
				"\t\t\t\t\t\t&& collector.Owner.RelationshipWith(u.Owner) == PlayerRelationship.Enemy)"));

			// On: the same enemies (every collector is the bot player's own unit), built once per tick, memoised per cell, plus the same reserved-crate term.
			Assert.That(m, Does.Contain("if (u.IsInWorld && !u.IsDead && player.RelationshipWith(u.Owner) == PlayerRelationship.Enemy && u.CanBeViewedByPlayer(player))"));
			Assert.That(m, Does.Contain("threatField.Reset(Info.EnemyAvoidanceRadius);"));
			Assert.That(m, Does.Contain("threatMemo[location] = cost = threatField.Cost(world.Map.CenterOfCell(location));"));
			Assert.That(m, Does.Contain("location => ThreatCost(location)\n\t\t\t\t\t+ (reservedCrateCells.Count > 0 && location != crateCell && reservedCrateCells.Contains(location) ? 10000 : 0));"));

			// The cap: every path goes through TakePath (old scan and reserve scan), and a capped scan resumes in the next bot tick.
			Assert.That(m, Does.Contain("\t\t\tBeginPathBudget();\n\t\t\tif (ReserveOn && TryReservedScan(bot, clock))"));
			Assert.That(m, Does.Contain("\t\t\t\tif (!TakePath(crateCollector, crate.Location))\n\t\t\t\t\tbreak;\n\n\t\t\t\tidleUnits.Remove(crateCollector);"));
			Assert.That(m, Does.Contain("\t\tbool SendToCrate(IBot bot, IBotUnitLeases leases, Actor collector, CPos cell)\n\t\t{\n\t\t\tif (Tried(collector, cell) || !TakePath(collector, cell))\n\t\t\t\treturn false;"));

			// A resumed scan skips the cells its round already searched (an unreachable crate is not searched again every tick); the round ends with an uncapped scan.
			Assert.That(m, Does.Contain("\t\t\tif (!pathCapHit)\n\t\t\t\ttriedPaths.Clear();"));
			Assert.That(m, Does.Contain("\t\t\tpathsLeft--;\n\t\t\ttriedPaths.Add(PathKey(collector, cell));"));
			Assert.That(m, Does.Contain("pathsLeft = PathFieldOn && Info.PathsPerScan > 0 ? Info.PathsPerScan : int.MaxValue;"));
			Assert.That(m, Does.Contain("scanForCratesCooldown.Start(clock.VisitTick, 1);"));
			Assert.That(m.Split("ResumeIfCapped(clock);").Length - 1, Is.EqualTo(3), "old scan, reserve normal mode, reserve hunt mode");

			// The field is counted, not timed.
			var f = Source("mods/Cameo/Traits/BotModules/CrateThreatField.cs");
			Assert.That(f, Does.Not.Contain("Stopwatch"));

			// SAFE-ROUTE-SHARED-01: the module times its two path searches for the DEV route report. These four DEV blocks are its only clock reads;
			// each start time is read by its report alone, so no decision and no release build sees one.
			Assert.That(m.Split("Stopwatch").Length - 1, Is.EqualTo(2));
			Assert.That(m.Split("fieldRouteStart").Length - 1, Is.EqualTo(2));
			Assert.That(m.Split("routeStart").Length - 1, Is.EqualTo(2));
			Assert.That(m, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tvar fieldRouteStart = System.Diagnostics.Stopwatch.GetTimestamp();\n#endif\n"));
			Assert.That(m, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tOpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(collector.Owner, \"crate_field\", fieldRouteStart);\n#endif\n"));
			Assert.That(m, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tvar routeStart = System.Diagnostics.Stopwatch.GetTimestamp();\n#endif\n"));
			Assert.That(m, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tOpenRA.Mods.CA.Traits.SafeRouteCA.RecordSince(collector.Owner, \"crate_local\", routeStart);\n#endif\n"));
		}

		// ChatGPT S6 F2 (P0, triage 0e5305ce): the engine path is target first (PathFinder.FindPathToTargetCell: "reversed and given target to source").
		static List<CPos> EnginePath(int length)
		{
			var source = new List<CPos>();
			for (var i = 0; i < length; i++)
				source.Add(new CPos(i, 3));

			source.Reverse();
			return source;
		}

		[Test]
		public void SafeRouteWaypointsWalkTheCheckedPathFromTheSourceSideAndNeverTakeTheTarget()
		{
			// 21 cells (0..20), target (20,3), source (0,3): every 5th cell from the source, toward the target.
			var w = CratePickupBotModule.SafeRouteWaypoints(EnginePath(21), 5, 16);
			Assert.That(w, Is.EqualTo(new[] { new CPos(5, 3), new CPos(10, 3), new CPos(15, 3) }));

			// Too short for one waypoint, a single cell, an empty or null path: none (the final Move to the crate cell still goes).
			Assert.That(CratePickupBotModule.SafeRouteWaypoints(EnginePath(5), 5, 16), Is.Empty);
			Assert.That(CratePickupBotModule.SafeRouteWaypoints(EnginePath(1), 5, 16), Is.Empty);
			Assert.That(CratePickupBotModule.SafeRouteWaypoints([], 5, 16), Is.Empty);
			Assert.That(CratePickupBotModule.SafeRouteWaypoints(null, 5, 16), Is.Empty);

			// Spacing 0 or less = 1: every cell between source and target.
			Assert.That(CratePickupBotModule.SafeRouteWaypoints(EnginePath(4), 0, 16), Is.EqualTo(new[] { new CPos(1, 3), new CPos(2, 3) }));
		}

		[Test]
		public void SafeRouteWaypointsAreBoundedAndOrdered()
		{
			foreach (var length in new[] { 2, 7, 50, 81, 200, 1000 })
			{
				var path = EnginePath(length);
				var w = CratePickupBotModule.SafeRouteWaypoints(path, 5, 16);
				Assert.That(w.Count, Is.LessThanOrEqualTo(16), $"length {length}");
				Assert.That(w, Does.Not.Contain(path[0]), "the target is the final Move, not a waypoint");
				for (var i = 1; i < w.Count; i++)
					Assert.That(w[i].X, Is.GreaterThan(w[i - 1].X), "source to target order");
			}
		}

		[Test]
		public void TheMoveFollowsTheCheckedPathThroughOneHelperUnderItsOwnRow()
		{
			Assert.That(AblationIds.CrateSafeRoute, Is.EqualTo("crate_safe_route"));
			var info = Activator.CreateInstance(typeof(CratePickupBotModuleInfo));
			Assert.That(typeof(CratePickupBotModuleInfo).GetField("FollowSafeRoute").GetValue(info), Is.EqualTo(false));
			Assert.That(typeof(CratePickupBotModuleInfo).GetField("SafeRouteWaypointSpacing").GetValue(info), Is.EqualTo(5));

			var m = Module();
			Assert.That(m, Does.Contain("bool SafeRouteOn => Info.FollowSafeRoute && switchesActive && !ablateSafeRoute.Off(player, AblationIds.CrateSafeRoute);"));

			// Both crate order sites go through QueueCrateMove with the route the check found; the only direct crate Move left is inside the helper.
			Assert.That(m, Does.Contain("var target = PathToNextCrate(crateCollector, crate, out var route);"));
			Assert.That(m, Does.Contain("QueueCrateMove(bot, crateCollector, target, route);"));
			Assert.That(m, Does.Contain("var target = PathToCell(collector, cell, out var route);"));
			Assert.That(m, Does.Contain("QueueCrateMove(bot, collector, target, route);"));
			Assert.That(m.Split("new Order(\"Move\", collector, target, true)").Length - 1, Is.EqualTo(1));
			Assert.That(m, Does.Not.Contain("new Order(\"Move\", crateCollector, target, true)"));
			Assert.That(m, Does.Contain("if (SafeRouteOn && path != null && path.Count > 1)\n\t\t\t\tforeach (var waypoint in SafeRouteWaypoints(path, Info.SafeRouteWaypointSpacing, MaxSafeRouteWaypoints))"));

			// Both path searches hand their path out (field and old lambda).
			Assert.That(m, Does.Contain("route = fieldPath;"));
			Assert.That(m, Does.Contain("route = path;"));

			// Failed-path memory: collector + locomotor + destination, never the crate cell alone.
			Assert.That(m, Does.Contain("readonly HashSet<(uint Collector, string Locomotor, CPos Cell)> triedPaths = [];"));
			Assert.That(m, Does.Contain("(collector.ActorID, collector.Info.TraitInfoOrDefault<MobileInfo>()?.Locomotor ?? \"\", cell);"));
			Assert.That(m, Does.Not.Contain("triedCells"));

			// An unsuitable collector does not block a suitable one: the scan, the reserve normal mode and the hunt retry each pick an untried unit.
			Assert.That(m, Does.Contain("idleUnits.Where(u => !Tried(u, crate.Location))).ClosestToIgnoringPath(crate);"));
			Assert.That(m, Does.Contain("idleUnits.Where(u => !Tried(u, cell)).ToList(), cell);"));
			Assert.That(m, Does.Contain("var alt = units.Where(u => !Tried(u, cell) && (cell - u.Location).Length <= maxProximity)"));

			var y = Source("packaging/ai.yaml");
			Assert.That(y.Split("FollowSafeRoute: true").Length - 1, Is.EqualTo(1), "armed once");
			var block = y.IndexOf("\n\tCratePickupBotModule:\n", StringComparison.Ordinal);
			Assert.That(y.IndexOf("\t\tFollowSafeRoute: true\n", StringComparison.Ordinal), Is.GreaterThan(block));
		}
	}
}
