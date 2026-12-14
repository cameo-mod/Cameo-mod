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
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// RAID-PATH-THREAT-01 (row raid_path_threat; RAID-R06-01/02 and R07-RAID-02): the threat-aware route cost, the whole-route sampled risk gate and the re-check of the corridor ahead.
	/// The search itself is the engine's; a small grid search stands in for it here so the cost function is proven on a short dangerous corridor against a longer clear one.
	/// </summary>
	[TestFixture]
	public sealed class RaidPathThreat01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";
		const int Invalid = int.MaxValue;

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		// A 4-neighbour Dijkstra over a w x h grid: 100 per step plus the custom cost of the entered cell; an Invalid cell is never entered. Ties break by cell order (fixed).
		static List<CPos> Search(int w, int h, CPos start, CPos goal, Func<CPos, int> custom)
		{
			var dist = new Dictionary<CPos, long> { [start] = 0 };
			var prev = new Dictionary<CPos, CPos>();
			var open = new SortedSet<(long D, int X, int Y)> { (0, start.X, start.Y) };
			while (open.Count > 0)
			{
				var (d, x, y) = open.Min;
				open.Remove(open.Min);
				var cell = new CPos(x, y);
				if (cell == goal)
					break;

				foreach (var (dx, dy) in new[] { (0, -1), (1, 0), (0, 1), (-1, 0) })
				{
					var n = new CPos(x + dx, y + dy);
					if (n.X < 0 || n.Y < 0 || n.X >= w || n.Y >= h)
						continue;

					var extra = custom(n);
					if (extra == Invalid)
						continue;

					var nd = d + 100 + extra;
					if (!dist.TryGetValue(n, out var old) || nd < old)
					{
						dist[n] = nd;
						prev[n] = cell;
						open.Add((nd, n.X, n.Y));
					}
				}
			}

			var path = new List<CPos>();
			for (var c = goal; c != start; c = prev[c])
				path.Add(c);

			path.Reverse();
			return path;
		}

		[Test]
		public void AShortDangerousCorridorLosesToALongerClearOne()
		{
			// from (0,4) to (19,4): the straight corridor along y = 4 holds a remembered defence over x = 5..14; the clear detour is one row up (y = 3), two cells longer.
			Func<CPos, bool> explored = _ => true;
			Func<CPos, int> threat = c => c.Y == 4 && c.X >= 5 && c.X <= 14 ? 3000 : 0;
			Func<CPos, int> noIncident = _ => 0;

			var steered = Search(20, 9, new CPos(0, 4), new CPos(19, 4), RaidRoute.ThreatAwareCost(explored, Invalid, threat, noIncident, 2000, 100));
			Assert.That(steered.Any(c => threat(c) > 0), Is.False, "k = 0.1 (the prior): the route takes the longer clear way");
			Assert.That(steered.Count, Is.GreaterThan(19), "and it is longer");

			var blind = Search(20, 9, new CPos(0, 4), new CPos(19, 4), RaidRoute.ThreatAwareCost(explored, Invalid, threat, noIncident, 2000, 0));
			Assert.That(blind.Count, Is.EqualTo(19), "k = 0: the old explored-only cost, the straight corridor");
			Assert.That(blind.Any(c => threat(c) > 0), Is.True);
		}

		[Test]
		public void AnUnexploredCellStaysInvalidAndAnIncidentCostsTheFadingPackageValue()
		{
			var cost = RaidRoute.ThreatAwareCost(c => c.X != 3, Invalid, _ => 0, c => c.Y == 1 ? 500 : 0, 2000, 100);
			Assert.That(cost(new CPos(3, 0)), Is.EqualTo(Invalid), "unexplored");
			Assert.That(cost(new CPos(2, 0)), Is.EqualTo(0), "explored and quiet");
			Assert.That(cost(new CPos(2, 1)), Is.EqualTo(100), "half-faded incident: 2000 x 0.5 x k 0.1");
			Assert.That(RaidRoute.ThreatAwareCost(_ => true, Invalid, _ => 5, _ => 0, 0, -3)(new CPos(0, 0)), Is.EqualTo(0), "a negative k reads as 0");
			Assert.That(RaidRoute.ThreatAwareCost(_ => true, Invalid, _ => int.MaxValue, _ => 0, 0, 4000)(new CPos(0, 0)), Is.EqualTo(RaidRoute.MaxThreatCellCost), "one cell never overflows the search");
			Assert.That(RaidRoute.ThreatAwareCost(_ => true, Invalid, _ => -50, _ => 0, 0, 100)(new CPos(0, 0)), Is.EqualTo(0), "a negative threat reads as none");
		}

		[Test]
		public void IncidentWeightFadesLinearlyAndNeverReadsAnExpiredIncident()
		{
			var incidents = new RaidIncidents();
			incidents.Add(new CPos(10, 10), 1000);
			Assert.That(incidents.WeightMilli(new CPos(11, 12), 1000, 3000, 2), Is.EqualTo(1000));
			Assert.That(incidents.WeightMilli(new CPos(11, 12), 2500, 3000, 2), Is.EqualTo(500));
			Assert.That(incidents.WeightMilli(new CPos(11, 12), 4000, 3000, 2), Is.EqualTo(0), "past the decay");
			Assert.That(incidents.WeightMilli(new CPos(14, 10), 1000, 3000, 2), Is.EqualTo(0), "out of the radius");
			Assert.That(incidents.WeightMilli(new CPos(10, 10), 500, 3000, 2), Is.EqualTo(0), "an incident from the future is not active");
		}

		[Test]
		public void AThreatCellBetweenTwoSafeWaypointsHoldsTheRaid()
		{
			var travel = Enumerable.Range(1, 40).Select(x => new CPos(x, 0)).ToList();
			Func<CPos, bool> passes = c => c.X != 13;
			var waypoints = RaidRoute.Waypoints(travel, 8);
			Assert.That(RaidRoute.FirstFailing(waypoints, passes), Is.EqualTo(-1), "the waypoint-only gate misses it");

			var samples = RaidRoute.SampleCells(travel, 4);
			Assert.That(samples.Select(c => c.X), Is.EqualTo(new[] { 1, 5, 9, 13, 17, 21, 25, 29, 33, 37, 40 }), "every 4th cell from the first, and the last");
			Assert.That(RaidRoute.FirstFailing(samples, passes), Is.EqualTo(3), "the sampled gate holds at the first failing cell");
		}

		[Test]
		public void TheSamplerKeepsTheLastCellAndHandlesShortAndEmptyRoutes()
		{
			Assert.That(RaidRoute.SampleCells(new List<CPos>(), 4), Is.Empty);
			Assert.That(RaidRoute.SampleCells(new[] { new CPos(2, 2) }, 4), Is.EqualTo(new[] { new CPos(2, 2) }));
			Assert.That(RaidRoute.SampleCells(new[] { new CPos(1, 0), new CPos(2, 0) }, 4), Is.EqualTo(new[] { new CPos(1, 0), new CPos(2, 0) }));
		}

		[Test]
		public void ANewThreatAheadOfAStillTargetsLeadTriggersAReplanAndOneBehindDoesNot()
		{
			var gate = Enumerable.Range(1, 40).Where(x => x % 4 == 1 || x == 40).Select(x => new CPos(x, 0)).ToList();
			var lead = new CPos(18, 0);
			var ahead = RaidRoute.NearestIndex(gate, lead);
			Assert.That(gate[ahead].X, Is.EqualTo(17));

			bool RiskyAhead(Func<CPos, bool> passes) => RaidRoute.FirstFailing(gate.Skip(ahead).ToList(), passes) >= 0;
			Assert.That(RiskyAhead(c => c.X != 29), Is.True, "revealed 11 cells ahead: replan or hold before the squad walks into it");
			Assert.That(RiskyAhead(c => c.X != 5), Is.False, "behind the lead: already walked, not a reason to stop");
			Assert.That(RiskyAhead(_ => true), Is.False, "a quiet corridor keeps the cheap early return");
			Assert.That(RaidRoute.NearestIndex(new List<CPos>(), lead), Is.EqualTo(0));
		}

		[Test]
		public void NCandidatesOverTheCapInOneTickProduceExactlyCapSearches()
		{
			var budget = new RaidRoute.SearchBudget();
			var granted = Enumerable.Range(0, 10).Count(_ => budget.Take(500, 3));
			Assert.That(granted, Is.EqualTo(3), "exactly the cap");
			Assert.That(budget.Used(500), Is.EqualTo(3));
			Assert.That(budget.Left(500, 3), Is.False, "the peek agrees: nothing left, and peeking does not count");
			Assert.That(budget.Used(500), Is.EqualTo(3));
			Assert.That(budget.Used(501), Is.EqualTo(0), "another tick reads 0");
			Assert.That(Enumerable.Range(0, 10).Count(_ => budget.Take(501, 3)), Is.EqualTo(3), "a new tick starts again from 0: the deferred ones go on");
			Assert.That(new RaidRoute.SearchBudget().Take(1, 0), Is.False, "a cap of 0 grants nothing");
		}

		[Test]
		public void ThreeHoldersAheadDoNotStarveTheFourthSquad()
		{
			// the evaluation's rule in miniature: every squad that got a plan (Ok or hold) is memoised and never searches again inside the memo window; a turned-away squad is retried first next tick
			var budget = new RaidRoute.SearchBudget();
			var memo = new HashSet<int>();
			var plannedAt = new Dictionary<int, int>();
			for (var tick = 1; tick <= 3; tick++)
				for (var squad = 0; squad < 4; squad++)
				{
					if (memo.Contains(squad))
						continue;

					if (!budget.Take(tick, 3))
						continue;

					memo.Add(squad);
					plannedAt[squad] = tick;
				}

			Assert.That(plannedAt[0], Is.EqualTo(1));
			Assert.That(plannedAt[2], Is.EqualTo(1));
			Assert.That(plannedAt[3], Is.EqualTo(2), "the fourth squad is planned on tick 2, not never");
		}

		[Test]
		public void ADeferredSearchIsNeitherAHoldNorAnIncidentAndPlansAreReused()
		{
			var plan = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarv.cs");
			Assert.That(plan, Does.Contain("if (threatAware && !raidSearchBudget.Take(World.WorldTick, RaidSearchesPerTick))"));
			Assert.That(plan, Does.Contain("plan.Deferred = true;"));
			var run = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs");
			Assert.That(run, Does.Contain("if (plan.Deferred)\n\t\t\t\t\t{\n\t\t\t\t\t\tdeferred++;\n\t\t\t\t\t\tif (firstDeferred < 0)\n\t\t\t\t\t\t\tfirstDeferred = idx;\n\n\t\t\t\t\t\tcontinue;"), "skipped, never a firstHold");
			Assert.That(run, Does.Contain("if (RaidPathThreatOn && !raidSearchBudget.Left(now, RaidSearchesPerTick))\n\t\t\t\treturn;"), "the travel step and the recon step return before any state change or incident");
			Assert.That(run, Does.Contain("if (deferred > 0)\n\t\t\t{\n\t\t\t\traidSquadCursor = firstDeferred;\n\t\t\t\traidNextEvalTick = now + 1;\n\t\t\t\treturn false;\n\t\t\t}"), "no decision on a partial set; the next tick starts at the first turned-away squad");
			Assert.That(run, Does.Contain("if (RaidPathThreatOn)\n\t\t\t\t\t\traidPlanMemo[s] = (now, cand.Cell, ceiling, plan);"), "held plans are memoised too");
			Assert.That(run, Does.Contain("\" searches=\" + (raidSearchBudget.Used(now) - searchesBefore) + \" deferred=\" + deferred"), "the per-call search count is on the pick line");
			Assert.That(run, Does.Contain("Func<CPos, bool> packagePasses = c => PassesRiskGate(c, packageValue);"), "one delegate for the package re-gate");
		}

		[Test]
		public void TheRowIsOffInCodeAndKeepsTheOldRouteBehindTheLatch()
		{
			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.RaidPathThreat.cs");
			Assert.That(info, Does.Contain("public readonly bool RaidPathThreat = false;"));
			Assert.That(info, Does.Contain("public readonly int RaidPathThreatKMilli = 100;"));

			var plan = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarv.cs");
			Assert.That(plan, Does.Contain("internal bool RaidPathThreatOn => Info.RaidPathThreat && !ablateRaidPathThreat.Off(Player, AblationIds.RaidPathThreat);"));
			Assert.That(plan, Does.Contain("RefineryLearn.Resolve(raidPathKnobs, RaidPathThreatKnob, Info.RaidPathThreatKMilli, 0, 4000)"));
			Assert.That(plan, Does.Contain("searchCost = RaidRoute.ExploredOnlyCost(Explored, PathGraph.PathCostForInvalidPath);"));
			Assert.That(plan, Does.Contain("var samples = RaidRoute.SampleCells(travel, RaidLaneSampleStep);"), "the RaidLanes sampler step, not a copy");
			Assert.That(plan, Does.Contain("plan.Hold = \"risk on route\";"));
			Assert.That(AblationIds.RaidPathThreat, Is.EqualTo("raid_path_threat"));
			Assert.That(RaidPathThreatKnobName(), Is.EqualTo("raid.path_threat_k"));
		}

		static string RaidPathThreatKnobName() => Regex.Match(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarv.cs"), "RaidPathThreatKnob = \"([^\"]+)\"").Groups[1].Value;

		[Test]
		public void TheRunReChecksTheCorridorAheadBeforeTheStillTargetEarlyReturn()
		{
			var run = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs");
			var at = run.IndexOf("if (run.LastOrderTick >= 0 && RaidCheb(dest, run.LastOrderCell) < 2 && !movers[0].IsIdle)", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0));
			var body = run.Substring(at, 900);
			Assert.That(body.IndexOf("RaidRemainingRouteRisky(run, leadCell, now)", StringComparison.Ordinal), Is.GreaterThan(0));
			Assert.That(body.IndexOf("RaidRemainingRouteRisky(run, leadCell, now)", StringComparison.Ordinal), Is.LessThan(body.IndexOf("run.LastOrderTick = now;", StringComparison.Ordinal)), "the check comes before the early return's stamp");
			Assert.That(run, Does.Contain("if (!RaidPathThreatOn || run.GateCells == null || run.GateCells.Count == 0)\n\t\t\t\treturn false;"), "row off = the old early return");
			Assert.That(run, Does.Contain("GateCells = plan.GateCells,"));
			Assert.That(run, Does.Contain("run.GateCells = plan.GateCells;"));
		}

		[Test]
		public void TheRowIsArmedInAllSixRaidBlocksAndHasItsSpecRowAndKnob()
		{
			var ai = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Regex.Matches(ai, @"(?m)^\t\tRaidPathThreat: true$").Count, Is.EqualTo(Regex.Matches(ai, @"(?m)^\t\tRaidHarvEnabled: true$").Count));
			var spec = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(spec, Does.Contain("raid_path_threat: restraint"));
			Assert.That(spec, Does.Contain("RaidPathThreat: true"));
			var learn = RepoFile("tools/ai/learnables.yaml");
			Assert.That(learn, Does.Contain("raid.path_threat_k:\n        rank: 321"));
		}
	}
}
