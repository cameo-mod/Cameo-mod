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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class EngineerSneak01Test
	{
		static string Source(string name)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			return File.ReadAllText(Path.Combine(dir.FullName, name)).Replace("\r\n", "\n");
		}

		[Test]
		public void InterleavedEngineerDrawsPreserveTankProbabilitiesChoicesAndNextDraw()
		{
			var seed = BotRng.PlayerSeed(37, 3);
			var old = new MersenneTwister(BotRng.ModuleSeed(seed, nameof(RaidLanes)));
			var tank = new MersenneTwister(BotRng.ModuleSeed(seed, nameof(RaidLanes)));
			var scout = new MersenneTwister(BotRng.ModuleSeed(seed, AblationIds.EngSneak));
			var prior = RaidLanes.Priors.Default;
			for (var i = 0; i < 128; i++)
			{
				var lanes = new[]
				{
					new RaidLanes.Features(1, 0.9, 0, 0, i % 3, 0.2),
					new RaidLanes.Features(1.2, 0.6, 0.3, 0, 0, i % 2)
				};
				var expected = RaidLanes.Probabilities(lanes, prior);
				var before = RaidLanes.Pick(expected, n => old.Next(n));
				SquadManagerBotModuleCA.PickSneakLane(lanes, prior, n => scout.Next(n), out _);
				var after = SquadManagerBotModuleCA.PickSneakLane(lanes, prior, n => tank.Next(n), out var actual);
				Assert.That(actual, Is.EqualTo(expected));
				Assert.That(after, Is.EqualTo(before));
			}

			Assert.That(tank.Next(int.MaxValue), Is.EqualTo(old.Next(int.MaxValue)));
		}

		[Test]
		public void StartsPreferUnexploredThenDistanceThenMapOrderAndSkipPreviousHops()
		{
			var a = new CPos(1, 0);
			var b = new CPos(3, 4);
			var c = new CPos(4, 3);
			var starts = new[] { a, b, c };
			var visited = new HashSet<CPos>();
			foreach (var expected in new[] { b, c, a })
			{
				Assert.That(SquadManagerBotModuleCA.SneakStart(starts, p => p == a, visited, default, out var actual), Is.True);
				Assert.That(actual, Is.EqualTo(expected));
				visited.Add(actual);
			}

			Assert.That(SquadManagerBotModuleCA.SneakStart(starts, _ => false, visited, default, out _), Is.False);
		}

		[Test]
		public void OneOpportunityRespectsAllowancePendingAndQueueCaps()
		{
			Assert.That(UnitBuilderBotModuleCA.ScoutAllowance(0, false, -1, 100), Is.Zero);
			Assert.That(UnitBuilderBotModuleCA.ScoutAllowance(0, true, 99, 100), Is.Zero);
			Assert.That(UnitBuilderBotModuleCA.ScoutAllowance(3, true, 0, 100), Is.EqualTo(3));
			Assert.That(UnitBuilderBotModuleCA.ScoutAllowance(0, true, -1, 100), Is.EqualTo(1));
			var one = UnitBuilderBotModuleCA.ScoutAllowance(0, true, 100, 100);
			Assert.That(one, Is.EqualTo(1));
			Assert.That(EngineerBotModule.CapturerNeeded(0, 1, one), Is.False);
			Assert.That(EngineerBotModule.CapturerNeeded(1, 0, one), Is.False);
			Assert.That(UnitBuilderBotModuleCA.CapturerCapAdmits(10, 0, 0, 0, 1, one, 0, 100, 100), Is.True);
			Assert.That(UnitBuilderBotModuleCA.CapturerCapAdmits(10, 0, 0, 0, 1, one, 1, 100, 100), Is.False);
			Assert.That(UnitBuilderBotModuleCA.CapturerCapAdmits(10, 1, 0, 0, 1, one, 0, 100, 100), Is.False);
		}

		[Test]
		public void LossGrowthDecayAndExplorationExit()
		{
			var first = EngineerBotModule.ScoutDelay(0, 1500, 200, true);
			var second = EngineerBotModule.ScoutDelay(first, 1500, 200, true);
			Assert.That(first, Is.EqualTo(3000));
			Assert.That(second, Is.EqualTo(6000));
			Assert.That(EngineerBotModule.ScoutDelay(second, 1500, 200, false), Is.EqualTo(first));
			Assert.That(EngineerBotModule.ScoutDelay(second, 1500, 200, true), Is.EqualTo(6400));
			Assert.That(EngineerBotModule.ScoutDelay(0, 100, 150, true), Is.EqualTo(150));
			Assert.That(EngineerBotModule.ScoutOpen(true, true), Is.True);
			Assert.That(EngineerBotModule.ScoutOpen(true, false), Is.False);
			Assert.That(EngineerBotModule.ScoutOpen(false, true), Is.False);
			var starts = new[] { new CPos(1, 2) };
			var hops = new HashSet<CPos>();
			Assert.That(SquadManagerBotModuleCA.SneakStart(starts, _ => true, hops, default, out _, true), Is.False);
			Assert.That(SquadManagerBotModuleCA.SneakStart(starts, _ => true, hops, default, out _), Is.True);
		}

		[Test]
		public void RefusedLostAndReplacedLeasesCannotBeEnded()
		{
			var held = new BotLease(nameof(EngineerBotModule), BotLeasePurpose.Capture, 1, 20, 7, 2);
			Assert.That(EngineerBotModule.SneakHeld(held, 7, 2), Is.True);
			Assert.That(EngineerBotModule.SneakHeld(null, 7, 2), Is.False);
			Assert.That(EngineerBotModule.SneakHeld(held, 6, 2), Is.False);
			Assert.That(EngineerBotModule.SneakHeld(held, 7, 1), Is.False);
			Assert.That(EngineerBotModule.SneakHeld(held with { Owner = "other" }, 7, 2), Is.False);
			Assert.That(EngineerBotModule.SneakHeld(held with { Purpose = BotLeasePurpose.Mission }, 7, 2), Is.False);
		}

		[Test]
		public void RealCallersShareSelectionAndOnlyTankPublishesToTheRaidBoard()
		{
			const string root = "OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.";
			var sneak = Source(root + "TankSneak.cs");
			var lanes = Source(root + "RaidLanes.cs");
			Assert.That(sneak, Does.Contain("SelectDestination(m, leader, ctx, destBuf, hopped, out dest)"));
			Assert.That(sneak, Does.Contain("TankSneakPlay.SelectDestination(this, mover, ctx, journey.Sites, journey.Visited"));
			Assert.That(sneak, Does.Contain("new SneakPath(m, null).BuildRoute").And.Contain("new SneakPath(this, journey).BuildRoute"));
			Assert.That(sneak, Does.Contain("TankSneak.PickTarget(list, leader.Location.X, leader.Location.Y)"));
			Assert.That(lanes, Does.Contain("RaidLaneRecency(buckets[k], now, journey?.History)"));
			Assert.That(lanes, Does.Contain("RaidLaneRecordUse(buckets[choice], now, journey?.History)"));
			Assert.That(lanes, Does.Contain("journey == null ? n => BotRng.For(Player, nameof(RaidLanes)).Next(n) : journey.Draw"));
		}

		[Test]
		public void ScoutYieldsToTechContestAndAlliesButRechecksAVetoAtTheExistingRetryTick()
		{
			var memos = new Dictionary<uint, RouteRetryMemo>();
			RouteRetryRules.Refuse(memos, 17, 100, 25, 100);
			var retry = memos[17].NextTick;

			Assert.That(EngineerBotModule.SneakHandoffAllowed(false, false, retry - 1, retry), Is.False);
			Assert.That(EngineerBotModule.SneakHandoffAllowed(false, false, retry, retry), Is.True);
			Assert.That(EngineerBotModule.SneakHandoffAllowed(true, false, retry, retry), Is.False);
			Assert.That(EngineerBotModule.SneakHandoffAllowed(false, true, retry, retry), Is.False);
			Assert.That(EngineerBotModule.SneakBaseTarget(true, true, true), Is.True, "a base anchor can be approached alone");
			Assert.That(EngineerBotModule.SneakBaseTarget(false, true, true), Is.False, "an ordinary escorted objective stays in its own pipeline");
		}

		[Test]
		public void RearRouteKeepsTheSafeApproachAndVetoesAKnownFiringCell()
		{
			var target = new CPos(12, 12);
			var rear = new CPos(6, 12);
			var entrance = new CPos(11, 12);
			var route = new[] { rear, new CPos(9, 12), new CPos(10, 12), entrance };

			Assert.That(EngineerBotModule.SneakRearAnchor(new[] { rear, target }, target), Is.EqualTo(rear));
			Assert.That(EngineerBotModule.SneakRearAnchor(new[] { target }, target), Is.Null);
			Assert.That(EngineerBotModule.SneakRearCell(entrance, target, rear), Is.True);
			Assert.That(EngineerBotModule.SneakRearCell(new CPos(13, 12), target, rear), Is.False);
			Assert.That(EngineerBotModule.SneakRouteAccepts(route, 0, target, 3, 0, _ => 1, _ => false), Is.True,
				"regional threat can coexist with a clear rear outside the observed firing envelope");
			Assert.That(EngineerBotModule.SneakRouteAccepts(route, 0, target, 3, 3, _ => 0, cell => cell == route[2]), Is.False);
			Assert.That(EngineerBotModule.SneakRouteAccepts(route, 0, target, 3, 3, _ => 0, cell => cell == entrance), Is.False);
			Assert.That(EngineerBotModule.SneakWaypoints(route, 10, 2, target), Is.EqualTo(new[] { route[2], entrance }));
		}

		[Test]
		public void ExhaustedScoutWaitsOnlyInAClearCellAndKeepsTheOriginalLeaseDeadline()
		{
			Assert.That(EngineerBotModule.SneakWaitIsSafe(false, 0), Is.True);
			Assert.That(EngineerBotModule.SneakWaitIsSafe(true, 0), Is.False, "known firing range requires retreat");
			Assert.That(EngineerBotModule.SneakWaitIsSafe(false, 1), Is.False, "regional exposure also requires retreat while stationary");

			var code = Source("OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs");
			var wait = code.IndexOf("void WaitForSneakRetry(", StringComparison.Ordinal);
			var end = code.IndexOf("void SkipReachedSneakLegs(", wait, StringComparison.Ordinal);
			var body = code[wait..end];
			Assert.That(body, Does.Contain("sneakOrdered = world.WorldTick;").And.Not.Contain("sneakStarted ="));
			Assert.That(body, Does.Contain("PartCaptureHome(bot, leases, mover);").And.Contain("ClearSneak();"));
			Assert.That(code, Does.Contain("now - sneakStarted >= Info.LeaseTicks"));
		}

		[Test]
		public void VisibilityPrecedesStateAndTheScoutReturnsToCapture()
		{
			var code = Source("OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs");
			Assert.That(code, Does.Contain("!a.CanBeViewedByPlayer(player) || a.IsDead || !a.IsInWorld || a.Owner == player"));
			Assert.That(code, Does.Contain("!target.CanBeViewedByPlayer(player) || !Judge(target, out var owner)"));
			Assert.That(code, Does.Contain("TrySneakHandoff(bot, leases, mover, target)").And.Contain("target, points, route, fromSneak: true"));
			Assert.That(code, Does.Contain("sneakLeg >= sneakPath.Count").And.Contain("now - sneakStarted >= Info.LeaseTicks"));
			Assert.That(code, Does.Contain("world.WorldTick >= sneakRetry").And.Contain("leases.Release(sneakMover, LeaseOwner, sneakToken)"));
			Assert.That(code, Does.Contain("BotRng.For(player, AblationIds.EngSneak)").And.Contain("journey != null && RememberOn"));
			Assert.That(AblationIds.EngSneak, Is.EqualTo("eng_sneak"));
		}
	}
}
