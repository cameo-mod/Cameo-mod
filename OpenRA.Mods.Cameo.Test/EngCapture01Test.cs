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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-CAPTURE-01, first slice F-1 + F-2 + F-8 (ENGINEER_CAPTURE_RCA_01 7fb50f5a). Since the fog-honest change the generic capture pass assigned no engineer:
	// R1 the ranking spends the 3-searches-per-tick cap, so the route gate of the same visit is always deferred; R2 a defended target burns the 2000-cell expansion budget
	// inside its own approach ring, which the exposure gate forgives anyway; F-8 the fog gate counted a never-seen frozen record as a memory.
	// World-free: the real EngineerRouteMemo and InApproach/ExposedCells run here; the flow of one visit is a small model of the per-tick cap, tied to SafeRoute by source-order pins.
	[TestFixture]
	public sealed class EngCapture01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Engineer() => Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");

		static string SafeRouteBody(string e)
		{
			var start = e.IndexOf("List<CPos> SafeRoute(Actor capturer, Actor target, string caller = \"\",", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			return e.Substring(start, e.IndexOf("// CA parent verbatim, kept for MaxExposedRouteCells < 0", start, StringComparison.Ordinal) - start);
		}

		static List<CPos> Route(params int[] x) => x.Select(i => new CPos(i, 0)).ToList();

		// ---- F-1: the route memo ----

		[Test]
		public void AFoundRouteIsServedAgainInTheSameTickForTheSamePairOnly()
		{
			var memo = new EngineerRouteMemo();
			var route = Route(1, 2, 3);
			memo.Store(100, 7, 21, route);

			Assert.That(memo.TryGet(100, 7, 21, out var hit), Is.True);
			Assert.That(hit, Is.SameAs(route), "the same route, not a second search");
			Assert.That(memo.TryGet(100, 7, 22, out _), Is.False, "another target is another pair");
			Assert.That(memo.TryGet(100, 8, 21, out _), Is.False, "another capturer is another pair");
		}

		[Test]
		public void ARouteIsNeverServedInALaterTick()
		{
			var memo = new EngineerRouteMemo();
			memo.Store(100, 7, 21, Route(1, 2, 3));

			Assert.That(memo.TryGet(101, 7, 21, out _), Is.False, "the next tick decides afresh: danger and the map move");
			Assert.That(memo.Count, Is.EqualTo(0), "the memo rolled over, it never grows across ticks");
			Assert.That(memo.TryGet(100, 7, 21, out _), Is.False, "and an old tick is not served back either");
		}

		[Test]
		public void OnlyAFoundRouteIsRemembered()
		{
			var memo = new EngineerRouteMemo();
			memo.Store(100, 7, 21, null);
			memo.Store(100, 7, 22, []);

			Assert.That(memo.Count, Is.EqualTo(0), "a deferred, overrun or missing route is not remembered: the next call decides afresh and every refusal still counts as before");
			Assert.That(memo.TryGet(100, 7, 21, out _), Is.False);
			Assert.That(memo.TryGet(100, 7, 22, out _), Is.False);
		}

		// ---- F-1: the R1 repro (>= 3 open targets, cap 3) ----

		// The per-tick search cap of SafeRoute (SafeRouteCallsPerTick) and the one-visit flow of QueueCaptureOrders: RankBySafety searches the nearest tries*2 targets
		// (a deferred one scores worst), then TryRoute searches the top `tries` again as its gate.
		sealed class CapModel
		{
			readonly EngineerRouteMemo memo = new();
			readonly bool reuse;
			readonly int cap;
			int tick = -1;
			int calls;

			public int Searches;

			public CapModel(bool reuse, int cap)
			{
				this.reuse = reuse;
				this.cap = cap;
			}

			public List<CPos> Search(int now, uint capturer, uint target)
			{
				if (reuse && memo.TryGet(now, capturer, target, out var hit))
					return hit;

				if (tick != now)
				{
					tick = now;
					calls = 0;
				}

				if (calls >= cap)
					return null;

				calls++;
				Searches++;
				var route = Route(0, 1, 2);
				if (reuse)
					memo.Store(now, capturer, target, route);

				return route;
			}
		}

		// Returns the assigned target id, 0 when the visit assigns nothing.
		static uint Visit(CapModel model, int now, uint capturer, uint[] nearestFirst, int tries)
		{
			var ranked = nearestFirst.Take(tries * 2)
				.Select(t => (Target: t, Found: model.Search(now, capturer, t) != null))
				.OrderByDescending(x => x.Found)
				.Take(tries)
				.Select(x => x.Target)
				.ToList();

			foreach (var t in ranked)
				if (model.Search(now, capturer, t) != null)
					return t;

			return 0;
		}

		[Test]
		public void TheOldFlowAssignsNothingWithThreeOrMoreOpenTargetsAtTheCap()
		{
			var old = new CapModel(reuse: false, cap: 3);
			Assert.That(Visit(old, 100, 1, [11, 12, 13, 14, 15, 16], 3), Is.EqualTo(0u), "the ranking spent the cap, every gate search is deferred: R1");
		}

		[Test]
		public void TheRouteMemoLetsTheGateReuseTheRankingsRouteAndTheVisitAssigns()
		{
			var fixedFlow = new CapModel(reuse: true, cap: 3);
			Assert.That(Visit(fixedFlow, 100, 1, [11, 12, 13, 14, 15, 16], 3), Is.EqualTo(11u), "F-1: the nearest ranked target with a found route is assigned");
			Assert.That(fixedFlow.Searches, Is.EqualTo(3), "still three searches in the tick: the cap is not loosened, the gate adds none");
		}

		[Test]
		public void ALaterCapturerInTheSameTickStillFindsTheCapSpent()
		{
			// F-1 does not raise the per-tick search count (PERF: no spike after tick 10); the second capturer is served in a later visit.
			var model = new CapModel(reuse: true, cap: 3);
			Assert.That(Visit(model, 100, 1, [11, 12, 13, 14, 15, 16], 3), Is.EqualTo(11u));
			Assert.That(Visit(model, 100, 2, [11, 12, 13, 14, 15, 16], 3), Is.EqualTo(0u), "capturer 2 has no memo and the cap is spent");
			Assert.That(model.Searches, Is.EqualTo(3));
			Assert.That(Visit(model, 101, 2, [11, 12, 13, 14, 15, 16], 3), Is.EqualTo(11u), "the next tick it is searched and assigned");
		}

		[Test]
		public void TheSourceChecksTheMemoBeforeSpendingTheCallCapAndStoresOnlyAFoundRoute()
		{
			var body = SafeRouteBody(Engineer());
			var lookup = body.IndexOf("routeMemo.TryGet(world.WorldTick, capturer.ActorID, target.ActorID, out var memo)", StringComparison.Ordinal);
			var spend = body.IndexOf("routeCalls++;", StringComparison.Ordinal);
			var overrun = body.IndexOf("catch (RouteBudgetExceeded)", StringComparison.Ordinal);
			var empty = body.IndexOf("if (path.Count == 0)", StringComparison.Ordinal);
			var store = body.IndexOf("routeMemo.Store(world.WorldTick, capturer.ActorID, target.ActorID, path);", StringComparison.Ordinal);

			Assert.That(lookup, Is.GreaterThan(0), "SafeRoute consults the memo");
			Assert.That(spend, Is.GreaterThan(lookup), "a memo hit costs no search from the per-tick cap");
			Assert.That(store, Is.GreaterThan(overrun), "an overrun (null) is never stored");
			Assert.That(store, Is.GreaterThan(empty), "an empty path (null) is never stored");
			Assert.That(body, Does.Contain("var reuse = !sneakRear.HasValue && RouteReuseOn;"));
			Assert.That(body, Does.Contain("if (reuse)\n\t\t\t\trouteMemo.Store("), "off = nothing stored, nothing served: the old flow");
		}

		// ---- F-2: the approach ring charges no danger ----

		[Test]
		public void InApproachIsExactlyWhatExposedCellsForgives()
		{
			var target = new CPos(50, 50);
			for (var dx = -9; dx <= 9; dx++)
				for (var dy = -9; dy <= 9; dy++)
				{
					var cell = new CPos(50 + dx, 50 + dy);
					var exposed = EngineerBotModule.ExposedCells([(cell, 5)], target, 6);
					Assert.That(EngineerBotModule.InApproach(cell, target, 6), Is.EqualTo(exposed == 0), $"cell {dx},{dy}: in the approach = not exposed");
				}

			Assert.That(EngineerBotModule.InApproach(new CPos(56, 50), target, 6), Is.True, "exactly ApproachCells away is still the approach");
			Assert.That(EngineerBotModule.InApproach(new CPos(57, 50), target, 6), Is.False, "one more is not");
			Assert.That(EngineerBotModule.InApproach(new CPos(50, 50), target, 0), Is.True, "ApproachCells 0 = only the target cell");
			Assert.That(EngineerBotModule.InApproach(new CPos(51, 50), target, 0), Is.False);
		}

		// The cost the search charges per cell (the SafeRoute lambda after the budget check): the approach is free when the switch is on, whatever defenders stand there.
		static int Cost(bool approachFree, CPos cell, CPos target, int approachCells, int danger) =>
			approachFree && EngineerBotModule.InApproach(cell, target, approachCells) ? 0 : danger;

		[Test]
		public void TheApproachRingCostIsIndependentOfTheDefendersInIt()
		{
			var target = new CPos(50, 50);
			foreach (var defenders in new[] { 0, 1, 4, 50, 400 })
				Assert.That(Cost(true, new CPos(53, 50), target, 6, defenders), Is.EqualTo(0), $"{defenders} defenders: the ring charges nothing");

			Assert.That(Cost(true, new CPos(60, 50), target, 6, 4), Is.EqualTo(4), "outside the ring the danger is charged as before");
			Assert.That(Cost(false, new CPos(53, 50), target, 6, 4), Is.EqualTo(4), "switch off = the old cost, the ring is charged");
		}

		[Test]
		public void TheSourceChargesNoDangerInTheApproachAfterTheBudgetCheckAndKeepsTheOldCostOtherwise()
		{
			var body = SafeRouteBody(Engineer());
			var throwAt = body.IndexOf("throw new RouteBudgetExceeded();", StringComparison.Ordinal);
			var free = body.IndexOf("if (approachFree && InApproach(loc, approachTarget, approachCells))\n\t\t\t\t\t\t\treturn 0;", StringComparison.Ordinal);
			var danger = body.IndexOf("return Danger(capturer, loc);", StringComparison.Ordinal);

			Assert.That(throwAt, Is.GreaterThan(0));
			Assert.That(free, Is.GreaterThan(throwAt), "a ring cell still counts toward the expansion budget (the budget bounds the search, not the cost)");
			Assert.That(danger, Is.GreaterThan(free), "the old cost is the fallthrough");
			Assert.That(body, Does.Contain("var approachFree = RouteApproachFreeOn;"));
			Assert.That(body, Does.Contain("var approachCells = Info.ApproachCells;"), "the same ApproachCells the exposure gate and Waypoints use");
		}

		// ---- F-8: a frozen record counts as a memory only when a sighting filled it ----

		[Test]
		public void TheGateRemembersOnlyAValidFrozenRecordAndAddsNoRowOfItsOwn()
		{
			var gate = Source("mods/CA/Traits/BotModules/BotModuleLogic/FogEngCrateGate.cs");
			Assert.That(gate, Does.Contain("public static bool Remembered(OpenRA.Player player, Actor actor) =>\n\t\t\tplayer.FrozenActorLayer?.FromID(actor.ActorID) is { IsValid: true };"));
			Assert.That(gate, Does.Not.Contain("FromID(actor.ActorID) != null"), "the old presence-only test is gone");

			// F-8 rides on fog_engcrate: every caller of Admits is already under FogOn, so it needs no row of its own.
			var ids = Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.EngCapture01.cs");
			Assert.That(ids, Does.Contain("\"er_route_reuse\"").And.Contain("\"er_route_approach_free\""));
			Assert.That(ids.Split('\n').Count(l => l.Contains("public const string")), Is.EqualTo(2), "two rows: F-1 and F-2 only");
		}

		[Test]
		public void TheEngineMeaningOfIsValidIsASightingFilledRecordEmptiedOnDisposal()
		{
			// The F-8 premise, pinned at the engine: Owner is set only by RefreshState (a sighting) and cleared by Invalidate (disposal); the record itself exists from creation.
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			var layer = dir == null ? null : Path.Combine(dir.FullName, "engine", "OpenRA.Game", "Traits", "Player", "FrozenActorLayer.cs");
			if (layer == null || !File.Exists(layer))
				Assert.Inconclusive("engine sources not found above " + AppContext.BaseDirectory);

			var text = File.ReadAllText(layer).Replace("\r\n", "\n");
			Assert.That(text, Does.Contain("public bool IsValid => Owner != null;"));
			Assert.That(text, Does.Contain("public void RefreshState()\n\t\t{\n\t\t\tOwner = actor.Owner;"));
			Assert.That(text, Does.Contain("public void Invalidate()\n\t\t{\n\t\t\tOwner = null;"));
		}

		// ---- switches: off in code, armed in yaml, ablation rows ----

		[Test]
		public void TheSwitchesAreOffInCodeAndArmedInTheGenericbotYaml()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("public readonly bool RouteReuse = false;"));
			Assert.That(e, Does.Contain("public readonly bool RouteApproachFree = false;"));

			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var engineer = player.Single(n => n.Key == "EngineerBotModule").Value.Nodes;
			Assert.That(engineer.Single(n => n.Key == "RouteReuse").Value.Value, Is.EqualTo("true"));
			Assert.That(engineer.Single(n => n.Key == "RouteApproachFree").Value.Value, Is.EqualTo("true"));
		}

		[Test]
		public void TheRowsAreRegisteredAndEachSwitchIsAblatable()
		{
			Assert.That(AblationIds.EngRouteReuse, Is.EqualTo("er_route_reuse"));
			Assert.That(AblationIds.EngRouteApproachFree, Is.EqualTo("er_route_approach_free"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("er_route_reuse").And.Contain("er_route_approach_free"));

			var e = Engineer();
			Assert.That(e, Does.Contain("bool RouteReuseOn => Info.RouteReuse && !ablateRouteReuse.Off(player, AblationIds.EngRouteReuse);"));
			Assert.That(e, Does.Contain("bool RouteApproachFreeOn => Info.RouteApproachFree && !ablateRouteApproachFree.Off(player, AblationIds.EngRouteApproachFree);"));
		}
	}
}
