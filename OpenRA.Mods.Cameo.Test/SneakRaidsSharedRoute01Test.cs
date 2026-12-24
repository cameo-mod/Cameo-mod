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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SneakRaidsSharedRoute01Test
	{
		static string Source(string name)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			return File.ReadAllText(Path.Combine(dir.FullName, "OpenRA.Mods.CA/Traits/BotModules", name)).Replace("\r\n", "\n");
		}

		[Test]
		public void FiringRingAcceptsItsBoundaryAndRejectsAnUnarmedGroupOrBeyondRange()
		{
			Assert.That(SquadManagerBotModuleCA.InFiringRing(25, 5), Is.True);
			Assert.That(SquadManagerBotModuleCA.InFiringRing(26, 5), Is.False);
			Assert.That(SquadManagerBotModuleCA.InFiringRing(0, 5), Is.False);
			Assert.That(SquadManagerBotModuleCA.InFiringRing(0, 0), Is.False);
			Assert.That(SquadManagerBotModuleCA.InFiringRing(0, 0, true), Is.True);
		}

		[Test]
		public void SharedLethalReaderPreservesTheApproachFilterAndFailsClosedWhenOverCapacity()
		{
			var target = new CPos(5, 5);
			SafeRouteKnownLethal.Zone[] zones = [new(new CPos(8, 5), 2), new(new CPos(20, 20), 2)];
			var near = SafeRouteKnownLethal.Read(zones, target, 1, 1);
			Assert.That(near, Is.Not.Null);
			Assert.That(near(new CPos(6, 5)), Is.True);
			Assert.That(near(target), Is.False);
			Assert.That(near(new CPos(20, 20)), Is.False);
			Assert.That(SafeRouteKnownLethal.Read(zones, null, 0, 1), Is.Null);
		}

		[TestCase(128, 21, 525)]
		[TestCase(200, 33, 825)]
		public void HomeTripSurvivesOneDriftAndUsesShorterJoins(int side, int expected, int movingTicks)
		{
			var ring = TankSneak.Ring(0, 0, side - 1, side - 1, 3, 8);
			var arc = TankSneak.Arc(ring, 0, ring.Count / 2, true).ConvertAll(p => new CPos(p.X, p.Y));
			var budget = new SquadManagerBotModuleCA.RaidHomeBudget(0, ring.Count);
			var from = arc[0];
			var home = arc[^1];
			var index = 0;
			var legs = 0;
			var now = 0;
			while ((from - home).LengthSquared > 100)
			{
				Assert.That(budget.Remaining, Is.GreaterThan(0));
				now += 25;
				if (legs == 3)
				{
					// Lose eight cells of progress and two hundred ticks, preserving the unvisited arc.
					from = new CPos(from.X - 8, from.Y);
					now += 200;
				}

				Assert.That(budget.Stalled(now), Is.False);
				var hop = SquadManagerBotModuleCA.RaidHomeHop(from, arc, ref index, home);
				Assert.That(Math.Abs(hop.X - from.X), Is.LessThanOrEqualTo(12));
				Assert.That(Math.Abs(hop.Y - from.Y), Is.LessThanOrEqualTo(12));
				Assert.That(hop, Is.Not.EqualTo(from));
				from = hop;
				budget.Accepted(now);
				legs++;
			}

			Assert.That(legs, Is.EqualTo(expected));
			Assert.That(now, Is.EqualTo(movingTicks + 200));
			Assert.That(budget.Stalled(now + 899), Is.False);
			Assert.That(budget.Stalled(now + 900), Is.True);
		}

		[Test]
		public void FarSiteUsesShortSearchesAndSpacedOrders()
		{
			var from = new CPos(3, 10);
			var target = new CPos(99, 10);
			var points = new System.Collections.Generic.List<CPos> { from };
			for (var i = 0; i < 8; i++)
			{
				var hop = SquadManagerBotModuleCA.RaidHop(from, target);
				Assert.That((hop - from).LengthSquared, Is.EqualTo(144));
				var path = new CPos[13];
				for (var step = 0; step < path.Length; step++)
					path[step] = new CPos(from.X + step, from.Y);

				SquadManagerBotModuleCA.RaidWaypoints(points, path);
				from = hop;
			}

			Assert.That(from, Is.EqualTo(target));
			Assert.That(points[^1], Is.EqualTo(target));
			Assert.That(points.Count, Is.EqualTo(17));
			Assert.That(points[1], Is.EqualTo(new CPos(11, 10)));
			points.Clear();
			SquadManagerBotModuleCA.RaidWaypoints(points, [new CPos(1, 1), new CPos(2, 1), new CPos(2, 2)]);
			Assert.That(points[1], Is.EqualTo(new CPos(2, 1)));
		}

		[Test]
		public void ArmedHuntUsesOnlyItsCommittedTargetAndWithdrawalMovesBeforeTheServiceRuns()
		{
			var route = Source("SquadManagerBotModuleCA.SneakRaidSharedRoute.cs");
			var hunt = route[route.IndexOf("void SharedHunt(", StringComparison.Ordinal)..route.IndexOf("void StartSharedHuntExit(", StringComparison.Ordinal)];
			Assert.That(hunt, Does.Contain("RaidSharedTargetResolve(targetId"));
			Assert.That(hunt, Does.Not.Contain("PickSharedSite("));
			Assert.That(route, Does.Contain("const int SharedRaidCandidates = 3;"));
			Assert.That(route, Does.Contain("return service.Find(new SafeRouteCA.Request("));
			var exit = route[route.IndexOf("void StartCheckedSharedEscape(", StringComparison.Ordinal)..route.IndexOf("void FollowSharedEscape(", StringComparison.Ordinal)];
			Assert.That(exit, Does.Contain("ctx.Move(Id, ids, anchor, false);"));
			Assert.That(exit, Does.Not.Contain("FindSharedRaidRoute("));
			var hit = Source("SquadManagerBotModuleCA.HitAndRun.cs");
			Assert.That(hit, Does.Contain("now - sharedWaitStart >= 2 * rules.Wait"));
			Assert.That(hit, Does.Contain("payoff.EnemyEconDamage > strikeCredit"));
		}
	}
}
