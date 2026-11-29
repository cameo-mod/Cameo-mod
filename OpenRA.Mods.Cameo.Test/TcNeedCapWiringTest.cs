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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TEAM-CLUSTER-01 early slice tc_need_cap: the wiring of WaveNeedCap into the team order (allotments on the order, homes on the team, the join hold-back).
	[TestFixture]
	public class TcNeedCapWiringTest
	{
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

		[Test]
		public void AnOrderWithoutAllotmentsIsNotCapped()
		{
			var team = new TeamLeadTeam();
			var order = team.Issue("a", WPos.Zero, WPos.Zero, 0, 100);
			Assert.That(order.AllotOf("a"), Is.EqualTo(-1));
		}

		[Test]
		public void ASeatReadsItsAllotmentAndAnUncountedSeatStaysHome()
		{
			var team = new TeamLeadTeam();
			var order = team.Issue("a", WPos.Zero, WPos.Zero, 0, 100);
			order.SetAllotments(["a", "b"], [70, 5]);
			Assert.That(order.AllotOf("a"), Is.EqualTo(70));
			Assert.That(order.AllotOf("b"), Is.EqualTo(5));
			Assert.That(order.AllotOf("c"), Is.EqualTo(0), "a seat the leader did not count sends nothing");
		}

		[Test]
		public void AnAllInOrARallyOrderIsNeverCapped()
		{
			var team = new TeamLeadTeam();
			var allIn = team.Issue("a", WPos.Zero, WPos.Zero, 0, 100);
			allIn.SetAllotments(["a"], [10]);
			allIn.MarkAllIn("cap");
			Assert.That(allIn.AllotOf("a"), Is.EqualTo(-1));

			var rally = team.Issue("a", WPos.Zero, WPos.Zero, 0, 200);
			rally.SetAllotments(["a"], [10]);
			rally.MakeGatherOnly();
			Assert.That(rally.AllotOf("a"), Is.EqualTo(-1));
		}

		[Test]
		public void FreshPoolsNeedAFreshPoolAndAHomeAndComeInKeyOrder()
		{
			var team = new TeamLeadTeam();
			team.Publish("b", 5, 500, 100);
			team.Publish("a", 7, 700, 100);
			team.Publish("old", 9, 900, 10);
			team.Publish("homeless", 3, 300, 100);
			team.PublishHome("a", new WPos(1024, 0, 0));
			team.PublishHome("b", new WPos(2048, 0, 0));
			team.PublishHome("old", new WPos(4096, 0, 0));

			var fresh = team.FreshPools(110, 50);
			Assert.That(fresh.Select(f => f.Key), Is.EqualTo(new[] { "a", "b" }));
			Assert.That(fresh[0].Value, Is.EqualTo(700));
			Assert.That(fresh[0].Units, Is.EqualTo(7));
		}

		[Test]
		public void TheFirstUnitsGoUntilTheirValueReachesTheRoom()
		{
			long[] values = [40, 40, 40, 40];
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 100, 0), Is.EqualTo(3), "over by at most one unit");
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 80, 0), Is.EqualTo(2));
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 1000, 0), Is.EqualTo(4), "room above the pool: everything goes");
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 1, 0), Is.EqualTo(1));
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 0, 0), Is.EqualTo(0), "no room: nothing goes");
		}

		// Terra FIX_STATIC 1 on f347ff6f (Orchestrator ruling): a formed quiet squad is split, never admitted whole.
		[Test]
		public void AFormedSquadIsCutToTheRoomAndNeverJoinsWhole()
		{
			// Room 1 against a squad worth 10000 in units of 500: one unit stays, nineteen go back to the pool.
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(20, _ => 500, 1, 0), Is.EqualTo(1));

			// A squad inside the room joins whole.
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(3, _ => 40, 500, 0), Is.EqualTo(3));

			var wiring = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TcNeedCap.cs");
			Assert.That(wiring, Does.Contain("var cut = NeedCapCut(byDistance.Length, i => UnitValue(s.Units[byDistance[i]].Actor), valueRoom, unitRoom);"), "nearest to the target first");
			Assert.That(wiring, Does.Contain("unitsHangingAroundTheBase.AddRange(back);"));
			Assert.That(wiring, Does.Contain("if (valueRoom <= 0 && unitRoom <= 0)\n\t\t\t\treturn false;"));

			var pipeline = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(pipeline, Does.Contain("if (order != null && !NeedCapTrim(s, order))\n\t\t\t{\n\t\t\t\tDiagnosticSquadEvent(s, \"team_hold\", \"need_cap\");\n\t\t\t\tDismissSquad(s);\n\t\t\t\treturn true;"));
			Assert.That(pipeline, Does.Not.Contain("NeedCapRoom(order) =="), "no whole-squad admission on room alone");
		}

		// Terra FIX_STATIC 2 on f347ff6f (Orchestrator ruling): both limits, counted on the actual units.
		[Test]
		public void AMixedPoolKeepsSendingUntilTheUnitBarIsMet()
		{
			// One heavy unit and many light ones; allotment 500 in value, unit bar 5, value bar 500.
			var values = new long[12];
			values[0] = 1000;
			for (var i = 1; i < values.Length; i++)
				values[i] = 10;

			// By value alone the heavy unit fills the allotment: one unit, and the push bar is never passed.
			var byValue = SquadManagerBotModuleCA.NeedCapCut(values.Length, i => values[i], 500, 0);
			Assert.That(byValue, Is.EqualTo(1));
			Assert.That(TeamLeadCA.PushBarPassed(byValue, values.Take(byValue).Sum(), 1, 5, 500), Is.False);

			// With both limits the seat sends until the order holds the unit bar.
			SquadManagerBotModuleCA.NeedCapOpen(500, 0, 5, 0, 0, out var valueRoom, out var unitRoom);
			Assert.That((valueRoom, unitRoom), Is.EqualTo((500L, 5)));
			var cut = SquadManagerBotModuleCA.NeedCapCut(values.Length, i => values[i], valueRoom, unitRoom);
			Assert.That(cut, Is.EqualTo(5));
			Assert.That(TeamLeadCA.PushBarPassed(cut, values.Take(cut).Sum(), 1, 5, 500), Is.True);

			// A second join after the heavy unit went alone: the value room is used, the unit room is still open.
			SquadManagerBotModuleCA.NeedCapOpen(500, 1000, 5, 1, 1, out valueRoom, out unitRoom);
			Assert.That((valueRoom, unitRoom), Is.EqualTo((0L, 4)));
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(11, _ => 10, valueRoom, unitRoom), Is.EqualTo(4));

			// Light units first: the unit bar is met early, the value keeps the room open.
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(60, _ => 10, 500, 5), Is.EqualTo(50));

			// Both met: closed. A seat without an allotment never opens, whatever the order misses.
			SquadManagerBotModuleCA.NeedCapOpen(500, 500, 5, 5, 3, out valueRoom, out unitRoom);
			Assert.That((valueRoom, unitRoom), Is.EqualTo((0L, 0)));
			SquadManagerBotModuleCA.NeedCapOpen(0, 0, 5, 0, 0, out valueRoom, out unitRoom);
			Assert.That((valueRoom, unitRoom), Is.EqualTo((0L, 0)));
		}

		[Test]
		public void TheNextNearestSeatsAreOpenedWhenTheAllottedOnesLackTheUnits()
		{
			var members = new (string Key, long Pool, int TravelTicks)[] { ("a", 1000, 100), ("b", 300, 200), ("c", 300, 300), ("d", 300, 400) };
			int[] units = [1, 3, 3, 3];
			var allot = WaveNeedCap.Allot(members, 500);
			Assert.That(allot, Is.EqualTo(new long[] { 500, 0, 0, 0 }));

			WaveNeedCap.OpenForUnits(members, units, allot, 5);
			Assert.That(allot, Is.EqualTo(new long[] { 500, 1, 1, 0 }), "a holds 1 unit; b and c are opened for the unit bar of 5; d stays home");

			var enough = WaveNeedCap.Allot(members, 500);
			WaveNeedCap.OpenForUnits(members, [6, 3, 3, 3], enough, 5);
			Assert.That(enough, Is.EqualTo(new long[] { 500, 0, 0, 0 }), "the allotted seat holds the unit bar: nobody else is opened");

			var team = new TeamLeadTeam();
			var order = team.Issue("a", WPos.Zero, WPos.Zero, 0, 100);
			order.SetAllotments(["a", "b"], [500, 1], 5);
			Assert.That(order.AllotBarUnits, Is.EqualTo(5));
		}

		[Test]
		public void OffMeansNoCapAndTheRowIsArmedInTheGenericYamlOnly()
		{
			var info = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.TcNeedCap.cs");
			Assert.That(info, Does.Contain("public readonly bool TcNeedCapEnabled = false;"));
			Assert.That(info, Does.Contain("public readonly int TcNeedMarginPermille = 1250;"));

			var wiring = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TcNeedCap.cs");
			Assert.That(wiring, Does.Contain("internal bool TcNeedCapOn => ArmyLaunchArbiterOn && WaveMinActive && Info.TcNeedCapEnabled && !ablateTcNeedCap.Off(Player, AblationIds.TcNeedCap);"));
			Assert.That(wiring, Does.Contain("if (!TcNeedCapOn || order.HasProngs)\n\t\t\t\treturn;"), "a pincer order is never capped");
			Assert.That(wiring, Does.Contain("if (order == null || teamLeadKey == null || !TcNeedCapOn)\n\t\t\t\treturn false;"));
			Assert.That(wiring, Does.Contain("if (!capped)\n\t\t\t\treturn null;"));
			Assert.That(wiring, Does.Not.Contain("pools[i].Units / pools[i].Value"), "no unit count from an average value");
			Assert.That(wiring, Does.Contain("\"team_cluster.need_margin\""));
			Assert.That(AblationIds.TcNeedCap, Is.EqualTo("tc_need_cap"));

			var lead = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("else if (allIn != null)\n\t\t\t\torder.MarkAllIn(allIn);\n\t\t\telse\n\t\t\t\tNeedCapAllot(team, order, target, barUnits, barValue, now);"));
			Assert.That(lead, Does.Contain("var needCapped = NeedCapRoom(order, out var needCapValue, out var needCapUnits);\n\t\t\tif (needCapped && needCapValue <= 0 && needCapUnits <= 0)\n\t\t\t\treturn;"));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(yaml.Split("TcNeedCapEnabled: true").Length - 1, Is.EqualTo(6), "the six generic personalities");
			Assert.That(yaml.Split("TeamWaveFallbackEnabled: true\n\t\tTcNeedCapEnabled: true").Length - 1, Is.EqualTo(6));
		}
	}
}
