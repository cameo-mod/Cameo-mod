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
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// TRICKLE-FIX-01 (PT-1214-ARMY): the per-seat join waves launched at 3 to 6 units under the 12-unit tier bar (row sq_join_wave_min), and a closed Done order left its Rush
	/// squads attacking alone (row sq_repool_close). These are source-shape tests in the Squad02 pattern: they pin the wiring, the defaults and the spec rows. The live refusal
	/// of a join below the team bars is checked by the alone compile and the playtest, not here.
	/// </summary>
	[TestFixture]
	public class Squad02TrickleFixTest
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void JoinGateKeepsOwnFloorThenRequiresTeamPool()
		{
			var pipe = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");

			// The seat's own join floor still comes first; the team pool check follows it and applies only while the row is on.
			Assert.That(pipe, Does.Contain("if (unitsHangingAroundTheBase.Count(TeamLeadJoinable) < min)\n\t\t\t\treturn false;"));
			Assert.That(pipe, Does.Contain("return !ArmyJoinWaveMinOn || ArmyTeamPoolWaveMin();"));
			Assert.That(pipe, Does.Contain("internal bool ArmyJoinWaveMinOn => ArmyLaunchArbiterOn && Info.TeamJoinWaveMinEnabled && !ablateSqJoinWaveMin.Off(Player, AblationIds.SqJoinWaveMin);"));
		}

		[Test]
		public void TeamPoolCheckUsesTierBarsAndSoloBotKeepsOldRule()
		{
			var pipe = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");

			// A solo bot (no team) or WAVE-MIN off is true: the old join rule, unchanged.
			Assert.That(pipe, Does.Contain("bool ArmyTeamPoolWaveMin()\n\t\t{\n\t\t\tif (!WaveMinActive || teamLeadTeam == null)\n\t\t\t\treturn true;"));

			// With a team, the pool is never below the seat's own pool, and it is judged against the same tier bars as the wave gate.
			Assert.That(pipe, Does.Contain("var pool = teamLeadTeam.Pool(World.WorldTick, Info.TeamLeadPoolMaxAgeTicks);"));
			Assert.That(pipe, Does.Contain("return ArmyWaveMinGroup(System.Math.Max(unitsHangingAroundTheBase.Count, pool.Units), System.Math.Max(value, pool.Value));"));
		}

		[Test]
		public void CloseOrderRepoolsRushSquadsOnDoneOnly()
		{
			var pipe = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");

			// Only the two Done reasons re-pool; leader change, stall and no-target closes keep their old behaviour.
			Assert.That(pipe, Does.Contain("if (ArmyRepoolCloseOn && (reason == \"done_spent\" || reason == \"done_max_age\"))\n\t\t\t\tArmyRepoolPushed(order);"));
			Assert.That(pipe, Does.Contain("void ArmyRepoolPushed(TeamLeadOrder order)"));
			Assert.That(pipe, Does.Contain("foreach (var s in GetSquadsOfType(SquadCAType.Rush).ToList())"));
			Assert.That(pipe, Does.Contain("if (!s.IsValid || s.TeamPushSeq != order.Seq)"));
			Assert.That(pipe, Does.Contain("DismissSquad(s);"));
		}

		[Test]
		public void RowsHaveAblationIdsAndDefaultOff()
		{
			var ids = RepoFile(Bots + "BotModuleLogic/AblationIds.Squad02Pipeline.cs");
			Assert.That(ids, Does.Contain("public const string SqJoinWaveMin = \"sq_join_wave_min\";"));
			Assert.That(ids, Does.Contain("public const string SqRepoolClose = \"sq_repool_close\";"));

			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.Pipeline02.cs");
			Assert.That(info, Does.Contain("public readonly bool TeamJoinWaveMinEnabled = false;"));
			Assert.That(info, Does.Contain("public readonly bool TeamRepoolOnCloseEnabled = false;"));
		}

		[Test]
		public void PersonalityBlocksArmBothRows()
		{
			// Six personality blocks carry both rows, the same count as SquadPipeline02Enabled; classic has no pipeline and stays untouched.
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Regex.Matches(yaml, "\n\t\tTeamJoinWaveMinEnabled: true").Count, Is.EqualTo(6));
			Assert.That(Regex.Matches(yaml, "\n\t\tTeamRepoolOnCloseEnabled: true").Count, Is.EqualTo(6));
		}

		[Test]
		public void IncrementSpecCarriesBothRowsAsRestraint()
		{
			var spec = RepoFile("tools/ai/increment_switches.yaml");

			// Class rows (the loader requires one per group): both hold units back, so both are restraint.
			Assert.That(spec, Does.Contain("\n  sq_join_wave_min: restraint  #"));
			Assert.That(spec, Does.Contain("\n  sq_repool_close: restraint  #"));

			// Group patches set the same switch the personality blocks arm.
			Assert.That(spec, Does.Contain("\n  sq_join_wave_min:  # TRICKLE-FIX-01"));
			Assert.That(spec, Does.Contain("\n  sq_repool_close:  # TRICKLE-FIX-01"));
			Assert.That(spec, Does.Contain("    SquadManagerBotModuleCA:\n      TeamJoinWaveMinEnabled: true\n"));
			Assert.That(spec, Does.Contain("    SquadManagerBotModuleCA:\n      TeamRepoolOnCloseEnabled: true\n"));
		}
	}
}
