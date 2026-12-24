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

namespace OpenRA.Mods.Cameo.Test
{
	// TACTICS-01 T5 (tac_air_edge): an air strike may take an edge arc round the map when the whole path's remembered anti-air cost beats the
	// threat route, after the learned discount. Row off = the threat route only. Source pins; the air cost read is the router's (RegionRouterTest covers it).
	[TestFixture]
	public sealed class AirEdge01Test
	{
		const string States = "mods/CA/Traits/BotModules/Squads/States/AirStatesCA.cs";
		const string Part = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AirEdge.cs";
		const string InfoPart = "mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.AirEdge.cs";
		const string Ablation = "mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.AirEdge.cs";
		const string Iface = "mods/CA/Traits/BotModules/IBotRouteThreatRouter.cs";
		const string Router = "mods/Cameo/Traits/BotModules/BotSituation.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheEdgeCandidateIsOffByDefaultGatedAndOnlyBesideAThreatRoute()
		{
			var info = Source(InfoPart);
			var doc = Source(States);

			Assert.That(info, Does.Contain("public readonly bool AirEdgeOn = false;"), "off by default until armed in ai.yaml");
			Assert.That(info, Does.Contain("public readonly int AirEdgeBonusPermille = 200;"), "prior 200 permille");
			Assert.That(doc, Does.Contain("owner.SquadManager.AirEdgeOn"), "the switch gates the candidate");
			Assert.That(doc, Does.Contain("strikeRoute != null && strikeRoute.Count > 0"), "an edge arc only competes with a threat route");
			Assert.That(doc, Does.Contain("PreferAirEdge(owner.World.Map.CellContaining(leader.CenterPosition)"));
		}

		[Test]
		public void TheWholePathIsPricedNotOnlyTheWaypoints()
		{
			var part = Source(Part);

			// F1: each candidate, and the threat route, is priced over leader -> waypoints -> target, every leg sampled.
			Assert.That(part, Does.Contain("long PathCost(CPos from, IReadOnlyList<CPos> waypoints, CPos to)"), "one path price for every candidate");
			Assert.That(part, Does.Contain("var threatCost = PathCost(from, threatRoute, to);"), "the threat route is priced over its whole path");
			Assert.That(part, Does.Contain("var cost = PathCost(from, waypoints, to) * discount / 1000L;"), "each edge arc is priced over its whole path");
			Assert.That(part, Does.Contain("public const int AirEdgeLegSamples = 8;"), "perf budget: samples per leg");
		}

		[Test]
		public void TheExitIsChosenByCostAndTiesGoToTheShorterThenForwardArc()
		{
			var part = Source(Part);

			// F2: the exit is chosen among AirEdgeExitCandidates by cost; a tie goes to the shorter arc, then to the forward one.
			Assert.That(part, Does.Contain("public const int AirEdgeExitCandidates = 8;"), "perf budget: exits tried per route call");
			Assert.That(part, Does.Contain("var exit = (int)((long)k * ring.Count / AirEdgeExitCandidates);"));
			Assert.That(part, Does.Contain("(cost == edgeCost && (arc.Count < edgeLength || (arc.Count == edgeLength && forward && !edgeForward)))"), "shorter, then forward");
			Assert.That(part, Does.Contain("edge = edgeRoute != null && edgeCost < threatCost;"), "a tie keeps the threat route");
		}

		[Test]
		public void TheRingIsCachedOnceAndTheWaypointBudgetIsFixed()
		{
			var part = Source(Part);

			// N1: the ring is built once per game, not per route call.
			Assert.That(part, Does.Contain("if (airEdgeRing == null)"), "the ring is cached (N1)");
			Assert.That(part, Does.Contain("airEdgeRing = TankSneak.Ring("));
			Assert.That(part, Does.Contain("public const int AirEdgeWaypoints = 4;"), "order budget");
			Assert.That(part, Does.Not.Contain("QueueOrder("), "the candidate adds no order site (lease pin unchanged)");
		}

		[Test]
		public void TheKnobIsLearnedAndBoundedAndTheDevRowIsWired()
		{
			var part = Source(Part);
			var doc = Source(States);

			Assert.That(part, Does.Contain("public const string AirEdgeBonusKnob = \"tac.air_edge_bonus_permille\";"), "rank 388 key");
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(airEdgeKnobs, AirEdgeBonusKnob, Info.AirEdgeBonusPermille, 0, 1000)"), "learned through RefineryLearn, clamped 0-1000");

			// F3: the DEV-only row is the update source for the learned discount; it is compiled out of an official build.
			Assert.That(doc, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tprotected static void AirEdgeLog(SquadCA owner, AirEdgeChoice choice, double routeMs)"));
			Assert.That(doc, Does.Contain(".Str(\"topic\", \"air_edge\")"), "the row carries threat cost, both arc costs, discount, choice and arc length");
			Assert.That(doc, Does.Contain("AirEdgeLog(owner, choice, clock.Elapsed.TotalMilliseconds);"));
		}

		[Test]
		public void TheDevTimingRowReadsMsPerCallAndTheLookupCount()
		{
			var part = Source(Part);
			var doc = Source(States);

			// Worst case for one call: the threat route (4 waypoints) plus 8 exits x 2 directions (4 waypoints each), 8 samples per leg:
			// (4 + 1) * 8 + 16 * (4 + 1) * 8 = 680 region lookups. The row records the count and the time, so the 5 ms gate reads both.
			Assert.That(part, Does.Contain("static int PathCellCount(int waypointCount) => (waypointCount + 1) * AirEdgeLegSamples;"));
			Assert.That(part, Does.Contain("var lookups = PathCellCount(threatRoute.Count);"), "the threat route's cells are counted");
			Assert.That(part, Does.Contain("lookups += PathCellCount(waypoints.Count);"), "every candidate's cells are counted");
			Assert.That(part, Does.Contain("edge ? edgeLength : 0,\n\t\t\t\tlookups);"), "the lookup count rides on the choice");

			Assert.That(doc, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\tvar clock = System.Diagnostics.Stopwatch.StartNew();\n#endif"), "the timer exists in DEV builds only");
			Assert.That(doc, Does.Contain(".Int(\"route_us\", (int)(routeMs * 1000))"), "ms per call, in microseconds, on the row");
			Assert.That(doc, Does.Contain(".Int(\"lookups\", choice.Lookups)"), "the lookup count on the row");
		}

		[Test]
		public void TheRouterAnswersTheAirCostAndTheAblationIdIsSet()
		{
			Assert.That(Source(Iface), Does.Contain("int RememberedAirCost(IReadOnlyList<CPos> cells);"));

			var router = Source(Router);
			Assert.That(router, Does.Contain("int IBotRouteThreatRouter.RememberedAirCost(IReadOnlyList<CPos> cells)"));
			Assert.That(router, Does.Contain("RememberedThreatAtRegion(regions, index, true)"), "the air read, each region once");

			Assert.That(Source(Ablation), Does.Contain("public const string AirEdge = \"air_edge\";"));
		}
	}
}
