#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class HarvLeaveFallingBase01Test
	{
		[TestCase(9687, 0, 0, false)]
		[TestCase(8800, 5000, 0, false)]
		[TestCase(9687, 5000, 5000, false)]
		[TestCase(9687, 5000, 2000, true)]
		public void GameFiveFactoryLossOnlyTriggersWithRecentUncoveredArmedPressure(int killed, int armed, int cover, bool expected)
		{
			// First subsequent observed truck loss was at t9748. Cover values are fixture inputs.
			Assert.That(HarvWithdrawCA.Falling(9748, killed, 750, armed, cover), Is.EqualTo(expected));
		}

		[Test]
		public void SelectsByValueAndBreaksTiesByActorId()
		{
			Assert.That(HarvWithdrawCA.Preferred(1500, 9, 500, 7, 100), Is.True);
			Assert.That(HarvWithdrawCA.Preferred(500, 7, 1500, 9, 100), Is.False);
			Assert.That(HarvWithdrawCA.Preferred(1500, 7, 1500, 9, 100), Is.True);
			Assert.That(HarvWithdrawCA.Preferred(0, 7, 0, uint.MaxValue, 100), Is.False);
		}

		[Test]
		public void SafeExpensiveTruckDoesNotHideTheCheaperTruckAtRisk()
		{
			Assert.That(HarvWithdrawCA.Preferred(1500, 1, 0, uint.MaxValue, 0), Is.False);
			Assert.That(HarvWithdrawCA.Preferred(500, 2, 0, uint.MaxValue, 100), Is.True);
			Assert.That(HarvWithdrawCA.Preferred(1500, 1, 500, 2, 0), Is.False);
		}

		[Test]
		public void FallingBaseBlocksDockAndMiningUntilTheExistingDeadlineExpires()
		{
			var state = new HarvRegionOrders.HarvRegionOrderState();
			state.SetClosure(4, 850); // A regular ore stamp still allows docking.
			Assert.That(state.AllowsDock(4, 50), Is.True);
			Assert.That(state.TryGrant(2, 4, 900), Is.True);
			state.SetClosure(4, 750, falling: true);
			Assert.That(state.StableHash(), Is.Not.Zero);
			Assert.That(state.AllowsDock(4, 749), Is.False);
			Assert.That(state.Allows(2, 4, 749), Is.False, "a prior mining permit cannot override a falling base");
			Assert.That(state.AllowsDock(5, 749), Is.True);
			Assert.That(state.Expire(750, out var opened), Is.True);
			Assert.That(opened, Is.True);
			Assert.That(state.AllowsDock(4, 750), Is.True);
			Assert.That(state.Allows(3, 4, 750), Is.False, "the older ore stamp did not lose its own deadline");
			Assert.That(state.Allows(3, 4, 850), Is.True);
		}

		[Test]
		public void AClosedDockCanStillUnloadWhenNoOtherDockIsAllowed()
		{
			string EngineSource(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "engine", path));

			var search = EngineSource("DockClientManager.cs");
			Assert.That(search, Does.Contain("return allowed ?? (allowClosedFallback ? hosts.ClosestDock(self, this) : null);"));
			var move = EngineSource("MoveToDock.cs");
			Assert.That(move, Does.Contain("self.Location != dockCell && !policy.AllowsDock(self, dockCell)"));
			Assert.That(move, Does.Contain("allowClosedFallback: false, forceEnter: forceEnter, ignoreOccupancy: ignoreOccupancy) is { } alternate"));
			Assert.That(move, Does.Contain("dockHost = alternate.Trait;"));
		}

		[Test]
		public void AnIdleBlockedTruckReleasesAtTheGraceAndCanRetryOnlyOnce()
		{
			Assert.That(HarvWithdrawCA.IdleRelease(174, 100, 75, true), Is.False);
			Assert.That(HarvWithdrawCA.IdleRelease(175, 100, 75, false), Is.False);
			Assert.That(HarvWithdrawCA.IdleRelease(175, 100, 75, true), Is.True);
			Assert.That(HarvWithdrawCA.CanRetry(249, 100, 150, 1), Is.False);
			Assert.That(HarvWithdrawCA.CanRetry(250, 100, 150, 1), Is.True);
			Assert.That(HarvWithdrawCA.CanRetry(500, 250, 150, 2), Is.False);
		}

		[TestCase(2000, false)]
		[TestCase(2001, false)]
		[TestCase(1999, true)]
		public void FallbackDestinationMustBeSaferThanTheTruck(int risk, bool expected)
		{
			Assert.That(HarvWithdrawCA.Safer(risk, 2000), Is.EqualTo(expected));
		}

		[Test]
		public void LatePressureUsesTheOriginalLossDeadlineForTheClosure()
		{
			var state = new HarvRegionOrders.HarvRegionOrderState();
			const int loss = 100;
			const int trigger = 849;
			var end = HarvWithdrawCA.Deadline(loss, 750);
			Assert.That(HarvWithdrawCA.Falling(trigger, loss, 750, 2000, 0), Is.True);
			state.SetClosure(4, end, falling: true);
			Assert.That(state.AllowsDock(4, trigger), Is.False);
			Assert.That(HarvWithdrawCA.Falling(end, loss, 750, 2000, 0), Is.False);
			Assert.That(state.Expire(end, out var opened), Is.True);
			Assert.That(opened, Is.True);
			Assert.That(state.AllowsDock(4, end), Is.True);
		}

		[Test]
		public void RouteWireRejectsInvalidOrDiscontinuousCells()
		{
			var first = new CPos(1, 1);
			var next = new CPos(2, 1);
			var beyond = new CPos(4, 1);
			static string Print(CPos c) => c.Bits.ToString(CultureInfo.InvariantCulture);
			Assert.That(HarvRegionOrders.ReadWithdrawRoute(Print(first) + "," + Print(next), _ => true), Is.EqualTo(new[] { first, next }));
			Assert.That(HarvRegionOrders.ReadWithdrawRoute(Print(first) + "," + Print(next), c => c != next), Is.Null);
			Assert.That(HarvRegionOrders.ReadWithdrawRoute(Print(first) + "," + Print(beyond), _ => true), Is.Null);
			Assert.That(HarvRegionOrders.ReadWithdrawRoute(Print(first) + "," + Print(first), _ => true), Is.Null);
		}
	}
}
