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
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 100), Is.EqualTo(3), "over by at most one unit");
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 80), Is.EqualTo(2));
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 1000), Is.EqualTo(4), "room above the pool: everything goes");
			Assert.That(SquadManagerBotModuleCA.NeedCapCut(4, i => values[i], 1), Is.EqualTo(1));
		}

		// Terra FIX_STATIC on f347ff6f: a formed quiet squad must not join whole when it is far above the seat's room.
		[Test]
		public void AFormedSquadJoinsOnlyInsideTheOneUnitBound()
		{
			Assert.That(SquadManagerBotModuleCA.NeedCapFits(10000, 500, 1), Is.False, "room 1, squad 10000: back to the pool");
			Assert.That(SquadManagerBotModuleCA.NeedCapFits(120, 40, 100), Is.True, "three units of 40 against room 100: over by one unit");
			Assert.That(SquadManagerBotModuleCA.NeedCapFits(160, 40, 100), Is.False, "four units: one too many");
			Assert.That(SquadManagerBotModuleCA.NeedCapFits(40, 40, 0), Is.False, "no room");
			Assert.That(SquadManagerBotModuleCA.NeedCapFits(40, 40, 1), Is.True, "a single unit always fits while there is room");

			// Every group the pool join forms passes the squad test, whatever the unit values: no squad is formed and sent back.
			long[] values = [90, 10, 300, 40, 40, 700, 5];
			foreach (var room in new long[] { 1, 50, 100, 399, 400, 401, 1185, 5000 })
			{
				var cut = SquadManagerBotModuleCA.NeedCapCut(values.Length, i => values[i], room);
				long value = 0, largest = 0;
				for (var i = 0; i < cut; i++)
				{
					value += values[i];
					largest = Math.Max(largest, values[i]);
				}

				Assert.That(SquadManagerBotModuleCA.NeedCapFits(value, largest, room), Is.True, "room " + room);
			}

			var pipeline = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(pipeline, Does.Contain("if (order != null && !NeedCapSquadFits(s, order))\n\t\t\t{\n\t\t\t\tDiagnosticSquadEvent(s, \"team_hold\", \"need_cap\");\n\t\t\t\tDismissSquad(s);\n\t\t\t\treturn true;"));
		}

		[Test]
		public void AllottedValueIsCountedInUnitsByTheAverageOfEachPool()
		{
			var pools = new List<(string Key, int Units, long Value, WPos Home)>
			{
				("a", 7, 700, WPos.Zero),
				("b", 5, 1000, WPos.Zero),
				("c", 0, 0, WPos.Zero),
			};

			Assert.That(SquadManagerBotModuleCA.NeedCapUnits(pools, [700, 500, 0]), Is.EqualTo(7 + 2));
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
			Assert.That(wiring, Does.Contain("if (order == null || teamLeadKey == null || !TcNeedCapOn)\n\t\t\t\treturn long.MaxValue;"));
			Assert.That(wiring, Does.Contain("if (room == long.MaxValue)\n\t\t\t\treturn null;"));
			Assert.That(wiring, Does.Contain("\"team_cluster.need_margin\""));
			Assert.That(AblationIds.TcNeedCap, Is.EqualTo("tc_need_cap"));

			var lead = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("else if (allIn != null)\n\t\t\t\torder.MarkAllIn(allIn);\n\t\t\telse\n\t\t\t\tNeedCapAllot(team, order, target, barUnits, barValue, now);"));
			Assert.That(lead, Does.Contain("var needCapRoom = NeedCapRoom(order);\n\t\t\tif (needCapRoom == 0)\n\t\t\t\treturn;"));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(yaml.Split("TcNeedCapEnabled: true").Length - 1, Is.EqualTo(6), "the six generic personalities");
			Assert.That(yaml.Split("TeamWaveFallbackEnabled: true\n\t\tTcNeedCapEnabled: true").Length - 1, Is.EqualTo(6));
		}
	}
}
