#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// FOG-REMEMBER-FIX-02 (Terra FIX_STATIC on 7fd74dd5): the engineer's rank, gate, recheck, SafeRoute and the default SafePath read an unseen capture target
	// only through its frozen record (ObservedTargetOf / ObservedCellOf), and fail closed without one. No headless world: these pins read the source, as FogLeak01Test does.
	[TestFixture]
	public sealed class FogRemember02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Engineer() => Source("OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs");

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text.Substring(start, end - start);
		}

		[Test]
		public void TheRowOffRankStaysVerbatimAndTheObservedRankIsSeparate()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("return RankObserved(capturer, candidates, tries);"));
			Assert.That(e, Does.Contain("return candidates.OrderBy(t => (t.CenterPosition - capturer.CenterPosition).LengthSquared)"));
		}

		[Test]
		public void TheObservedRankReadsNoLiveTargetFields()
		{
			var rank = Between(Engineer(), "List<Actor> RankObserved(", "/// <summary>Orders the try-candidates");
			Assert.That(rank, Does.Contain("ObservedTargetOf(t)"));
			Assert.That(rank, Does.Contain("x.Seen.Value.Origin"));
			Assert.That(rank, Does.Contain("x.Seen.Value.Sell"));
			Assert.That(rank, Does.Contain(".Where(x => x.Seen != null)"), "a candidate with no usable record is dropped");
			Assert.That(rank, Does.Not.Contain("t.Location"));
			Assert.That(rank, Does.Not.Contain("t.CenterPosition"));
			Assert.That(rank, Does.Not.Contain("GetSellValue()"));
		}

		[Test]
		public void AnUnseenTargetIsObservedOnlyThroughItsRecordAndFailsClosed()
		{
			var e = Engineer();
			var observed = Between(e, "(WPos Origin, CPos Cell, int Sell)? ObservedTargetOf(Actor target)", "CPos? ObservedCellOf(Actor target)");
			Assert.That(observed, Does.Contain("if (!RememberOn || target.CanBeViewedByPlayer(player))"));
			Assert.That(observed, Does.Contain("if (fa == null || !RememberedUsable(fa))"));
			Assert.That(observed, Does.Contain("return null;"));
			Assert.That(e, Does.Contain("CPos? ObservedCellOf(Actor target) => !RememberOn ? target.Location : ObservedTargetOf(target)?.Cell;"));
		}

		[Test]
		public void AHiddenOrDestroyedTargetHasNoUsableRecord()
		{
			var e = Engineer();
			// A destroyed or hidden record is no evidence: RememberedUsable is the one predicate the observed reads share.
			Assert.That(e, Does.Contain("static bool RememberedUsable(FrozenActor fa) => FogEngCrateGate.RecordUsable(fa.IsValid, fa.Visible, fa.Hidden, fa.Shrouded);"));
		}

		[Test]
		public void TheGateRecheckAndWaypointsUseTheObservedCellAndFailClosed()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("var cell = ObservedCellOf(target);"));
			Assert.That(e, Does.Contain("ExposedCells(route.Select(c => (c, Danger(capturer, c))), cell.Value, Info.ApproachCells)"));
			Assert.That(e, Does.Contain("waypoints = Waypoints(route, Info.RouteWaypointSpacing, Info.ApproachCells, cell.Value);"));
			Assert.That(e, Does.Contain("var remaining = RemainingExposure(job.Route, a.Location, cell.Value, Info.ApproachCells, c => Danger(a, c));"));
			Assert.That(e, Does.Contain("if (fresh != null && ExposedCells(fresh.Select(c => (c, Danger(a, c))), cell.Value, Info.ApproachCells) <= Info.MaxExposedRouteCells)"));
			Assert.That(e, Does.Contain("var waypoints = Waypoints(fresh, Info.RouteWaypointSpacing, Info.ApproachCells, cell.Value);"));
			Assert.That(e, Does.Not.Contain("RemainingExposure(job.Route, a.Location, target.Location"));
			Assert.That(e, Does.Not.Contain("Waypoints(fresh, Info.RouteWaypointSpacing, Info.ApproachCells, target.Location)"));
			Assert.That(e, Does.Not.Contain("Waypoints(route, Info.RouteWaypointSpacing, Info.ApproachCells, target.Location)"));
		}

		[Test]
		public void SafeRouteAndTheDefaultSafePathReachAnUnseenTargetOnlyThroughItsRecord()
		{
			var e = Engineer();
			// Non-default routes: SafeRoute, used by the rank, the gate and the recheck. Default route: SafePath (MaxExposedRouteCells < 0).
			Assert.That(e, Does.Contain("if (mobile == null || targetCell == null || !mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, capturer.Location, targetCell.Value))"));
			Assert.That(e, Does.Contain("if (targetCell == null || !mobile.PathFinder.PathExistsForLocomotor(locomotor, capturer.Location, targetCell.Value))"));
			Assert.That(e, Does.Not.Contain("PathExistsForLocomotor(mobile.Locomotor, capturer.Location, target.Location)"));
			Assert.That(e, Does.Not.Contain("PathExistsForLocomotor(locomotor, capturer.Location, target.Location)"));
		}

		[Test]
		public void AnUnseenTargetsRingIsItsObservedCellNotItsLiveFootprint()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("var footprint = RememberOn && !target.CanBeViewedByPlayer(player)"));
			Assert.That(e, Does.Contain("? new HashSet<CPos> { targetCell.Value }"));
		}

		[Test]
		public void TheRowOffGateStillDefersToTheLiveTargetCellThroughObservedCellOf()
		{
			// ObservedCellOf is the live cell when the row is off, so the gate, the recheck and SafeRoute are verbatim on that path.
			var e = Engineer();
			Assert.That(e, Does.Contain("CPos? ObservedCellOf(Actor target) => !RememberOn ? target.Location : ObservedTargetOf(target)?.Cell;"));
		}
	}
}
