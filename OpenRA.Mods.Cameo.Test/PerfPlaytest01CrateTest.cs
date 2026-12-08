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
			Assert.That(m, Does.Contain("\t\t\t\tif (Tried(crate.Location))\n\t\t\t\t\tcontinue;\n\n\t\t\t\tif (!TakePath(crate.Location))\n\t\t\t\t\tbreak;\n\n\t\t\t\tidleUnits.Remove(crateCollector);"));
			Assert.That(m, Does.Contain("\t\tbool SendToCrate(IBot bot, IBotUnitLeases leases, Actor collector, CPos cell)\n\t\t{\n\t\t\tif (Tried(cell) || !TakePath(cell))\n\t\t\t\treturn false;"));

			// A resumed scan skips the cells its round already searched (an unreachable crate is not searched again every tick); the round ends with an uncapped scan.
			Assert.That(m, Does.Contain("\t\t\tif (!pathCapHit)\n\t\t\t\ttriedCells.Clear();"));
			Assert.That(m, Does.Contain("\t\t\tpathsLeft--;\n\t\t\ttriedCells.Add(cell);"));
			Assert.That(m, Does.Contain("pathsLeft = PathFieldOn && Info.PathsPerScan > 0 ? Info.PathsPerScan : int.MaxValue;"));
			Assert.That(m, Does.Contain("scanForCratesCooldown.Start(clock.VisitTick, 1);"));
			Assert.That(m.Split("ResumeIfCapped(clock);").Length - 1, Is.EqualTo(3), "old scan, reserve normal mode, reserve hunt mode");

			// The field is counted, not timed.
			var f = Source("mods/Cameo/Traits/BotModules/CrateThreatField.cs");
			Assert.That(f + m, Does.Not.Contain("Stopwatch"));
		}
	}
}
