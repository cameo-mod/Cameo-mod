#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// TEAM-CLUSTER-01 slice team_pincer, wiring v1: the entrance tables on a hand-made zone graph, and the pins of the wiring and the arming.
	[TestFixture]
	public class TeamPincerGateWiringTest
	{
		const int X = GateEntranceTables.Unreachable;

		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		// Zones: 0 start (10,10), 1 target (10,34), 2 side (30,10), 3 far side (30,30), 4 behind the target (10,50).
		// Gates: W (10,20) joins 0-1, N (20,10) joins 0-2, E (30,20) joins 2-3, S (20,30) joins 1-3, B (10,42) joins 1-4.
		static readonly CPos Home = new(10, 10);
		static readonly CPos West = new(10, 20);
		static readonly CPos South = new(20, 30);
		static readonly CPos Behind = new(10, 42);

		static GateEntranceTables Tables(int maxStarts = 4)
		{
			var centres = new[] { new CPos(10, 10), new CPos(10, 34), new CPos(30, 10), new CPos(30, 30), new CPos(10, 50) };
			var gates = new (CPos Gate, int A, int B)[] { (West, 0, 1), (new CPos(20, 10), 0, 2), (new CPos(30, 20), 2, 3), (South, 1, 3), (Behind, 1, 4) };
			var list = gates.Select(g => (LaneFootprint.From([g.Gate]), (IReadOnlyList<int>)new[] { g.A, g.B })).ToList();
			return new GateEntranceTables(new LaneGraph(1, centres, list), maxStarts);
		}

		[Test]
		public void TheEntrancesAreTheGatesOfTheTargetZone()
		{
			var t = Tables();
			Assert.That(t.EntrancesOf(1), Is.EquivalentTo(new[] { West, South, Behind }));
			Assert.That(t.EntrancesOf(-1), Is.Empty);
			Assert.That(t.EntrancesOf(99), Is.Empty);
		}

		[Test]
		public void AQueryDoesNoRouteWorkItself()
		{
			var t = Tables();
			t.EntrancesOf(1);
			Assert.That(t.HasWork, Is.False, "nothing asked yet");
			Assert.That(t.TravelCells(0, Home, West), Is.EqualTo(X), "the routes are asked for, not made");
			Assert.That(t.HasWork, Is.True);
			Assert.That(t.Step(0), Is.Zero);
			Assert.That(t.HasWork, Is.True);
			Assert.That(t.Step(100000), Is.GreaterThan(0));
			Assert.That(t.HasWork, Is.False);
			Assert.That(t.TravelCells(0, Home, West), Is.EqualTo(10));
		}

		[Test]
		public void TravelGoesAroundTheTargetZoneOrNotAtAll()
		{
			var t = Tables();
			t.EntrancesOf(1);
			t.Want(0);
			t.Step(100000);

			// West: the start zone is its approach zone, the travel is the straight line from the caller's cell.
			Assert.That(t.TravelCells(0, Home, West), Is.EqualTo(10));
			Assert.That(t.TravelCells(0, new CPos(10, 14), West), Is.EqualTo(6));

			// South: through the side zones 2 and 3 (40 cells on the zone graph), then from the gate into zone 3 to the entrance (14 cells).
			Assert.That(t.TravelCells(0, Home, South), Is.EqualTo(54));

			// Behind: zone 4 is reached only through the target zone. No flank.
			Assert.That(t.TravelCells(0, Home, Behind), Is.EqualTo(X));

			Assert.That(t.TravelCells(0, Home, new CPos(99, 99)), Is.EqualTo(X), "not an entrance that was handed out");
			Assert.That(t.TravelCells(77, Home, West), Is.EqualTo(X), "not a zone");
		}

		[Test]
		public void TheStagingCellIsTheFirstUsableCellBackFromTheEntrance()
		{
			var t = Tables();
			t.EntrancesOf(1);
			t.Want(0);
			t.Step(100000);

			// West, one hop: the start zone, on the line from the entrance back to the caller's cell.
			Assert.That(t.StagingCell(0, Home, West, 1, 64, c => c.Y < 20 ? 0 : 1, c => c.Y <= 15), Is.EqualTo(new CPos(10, 15)));
			Assert.That(t.StagingCell(0, Home, West, 1, 64, c => c.Y < 20 ? 0 : 1, c => c != new CPos(10, 19)), Is.EqualTo(new CPos(10, 18)),
				"the first cell is refused, the next one on the same line is taken (Sol FIX on cde68476)");
			Assert.That(t.StagingCell(0, Home, West, 1, 64, c => c.Y < 20 ? 0 : 1, _ => false), Is.Null, "no hidden cell");
			Assert.That(t.StagingCell(0, Home, West, 1, 3, c => c.Y < 20 ? 0 : 1, c => c.Y <= 15), Is.Null, "the search is bounded");
			Assert.That(t.StagingCell(0, Home, West, 1, 64, _ => 3, _ => true), Is.Null, "a cell of another zone is not taken");

			// South, one hop: zone 3, from the entrance back toward the gate the route came in by (30,20).
			Assert.That(t.StagingCell(0, Home, South, 1, 64, _ => 3, _ => true), Is.EqualTo(new CPos(21, 29)));

			// South, two hops: zone 2, from the gate onward (30,20) back toward the gate the route came in by (20,10).
			Assert.That(t.StagingCell(0, Home, South, 2, 64, _ => 2, _ => true), Is.EqualTo(new CPos(29, 19)));

			Assert.That(t.StagingCell(0, Home, Behind, 1, 64, _ => 4, _ => true), Is.Null, "no route that stays out of the target zone");
		}

		[Test]
		public void TheOldestStartZoneLeaves()
		{
			var t = Tables(1);
			t.EntrancesOf(1);
			t.Want(0);
			t.Step(100000);
			Assert.That(t.TravelCells(0, Home, West), Is.EqualTo(10));
			Assert.That(t.Want(2), Is.True);
			t.Step(100000);
			Assert.That(t.TravelCells(0, Home, West), Is.EqualTo(X), "asked again, to be stepped again");
			Assert.That(t.HasWork, Is.True);
		}

		[Test]
		public void OffMeansTheOldFanAndTheRowIsArmedInTheGenericYamlOnly()
		{
			var info = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.TeamPincerGate.cs");
			Assert.That(info, Does.Contain("public readonly bool TeamPincerGateEnabled = false;"));

			var wiring = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TeamPincerGate.cs");
			Assert.That(wiring, Does.Contain(
				"internal bool TeamPincerGateOn => TeamLeadPincerOn && Info.TeamPincerGateEnabled && !ablateTeamPincer.Off(Player, AblationIds.TeamPincer);"));
			Assert.That(wiring.Split("if (!TeamPincerGateOn)\n\t\t\t\treturn").Length - 1, Is.EqualTo(2), "both entry points leave first when the row is off");
			Assert.That(wiring, Does.Contain("if (gates.StagingCell(home, entrance, h, Usable) is { } cell)"), "the caller's tests run inside the bounded search");
			Assert.That(wiring, Does.Contain("bool Usable(CPos c) => legal(c) && (c - targetCell).LengthSquared >= standOff * standOff && reachable(c)\n"
				+ "\t\t\t\t&& (!found || TeamLeadCA.PincerSeparated(firstRally, map.CenterOfCell(c), Info.TeamLeadPincerMinSeparationCells));"));
			Assert.That(wiring, Does.Contain("if (found && candidate.Travel > (long)first.Travel * (1000 + slack) / 1000)\n\t\t\t\t\tbreak;"),
				"the slack starts at the first USABLE entrance");
			Assert.That(wiring, Does.Contain("\"team_cluster.gate_eta_slack\""));
			Assert.That(wiring, Does.Contain("\"team_cluster.stage_hops\""));
			Assert.That(wiring, Does.Not.Contain("World.Actors"), "terrain and the provider only");
			Assert.That(AblationIds.TeamPincer, Is.EqualTo("team_pincer"));

			var push = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.PincerPush.cs");
			Assert.That(push, Does.Contain("if (TeamPincerGateStaging(home, order.Target, Legal, Reachable, standOff, out rally0, out rally1, out var gateDetail))"));
			var lead = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("if (TeamPincerGateStaging(home, target, Legal, Reachable, standOff, out var gate0, out var gate1, out var gateDetail))"));
			Assert.That(lead, Does.Contain("TeamLeadPincerPlan(order, from, target, now);\n\t\t\tTeamPincerGatePrefetch(rally, target);"));

			var module = Source("mods/Cameo/Traits/BotModules/GateEntrancesBotModule.cs");
			Assert.That(module, Does.Contain("if (tables == null)\n\t\t\t\treturn;\n\n\t\t\t// The topology is gone"), "no graph and no budget until the squad manager asks");
			Assert.That(module, Does.Contain("if (!Refresh())\n\t\t\t{\n\t\t\t\tBudget().SetPending(seat, false);\n\t\t\t\treturn;\n\t\t\t}"), "no share without a topology");
			Assert.That(module, Does.Contain("protected override void TraitDisabled(Actor self)\n\t\t{\n\t\t\tif (tables == null)\n\t\t\t\treturn;\n\n"
				+ "\t\t\tBudget().SetPending(seat, false);\n\t\t\ttables = null;"), "a disabled module gives its share back at once");
			Assert.That(module, Does.Contain("accept == null ? Hidden : c => Hidden(c) && accept(c)"));
			Assert.That(module, Does.Contain("seat = player.InternalName + \"#entrances\";"), "its own seat at the lane budget");

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(yaml.Split("TeamPincerGateEnabled: true").Length - 1, Is.EqualTo(6), "the six generic personalities");
			Assert.That(yaml.Split("TcNeedCapEnabled: true\n\t\tTeamPincerGateEnabled: true").Length - 1, Is.EqualTo(6));
			Assert.That(yaml.Split("\tGateEntrancesBotModule:\n\t\tRequiresCondition: genericbot\n").Length - 1, Is.EqualTo(1));
		}
	}
}
