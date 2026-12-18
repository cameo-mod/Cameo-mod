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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// TRICKLE-FIX-01 (PT-1214-ARMY, Research 15): the per-seat join waves launched under the tier bar (sq_join_wave_min), a closed Done order left its Rush squads
	/// attacking alone (sq_repool_close), a remnant recommitted alone (army_remnant), the arrived value was pro rata by count (tl_arrived_exact), the bar timeout pushed
	/// into the engage line (tl_timeout_engage), and the pincer skips were silent (DEV reasons). Mostly source-shape tests in the Squad02 pattern; the join total is checked
	/// by value. The live behaviour is checked by the alone compile and the playtest.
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

			// The seat's own join floor still comes first; the team pool check follows it, skips an all-in order (F4), and applies only while the row is on.
			Assert.That(pipe, Does.Contain("if (unitsHangingAroundTheBase.Count(TeamLeadJoinableCount) < min)\n\t\t\t\treturn false;"));
			// PT1218 review: this gate only COUNTS, so it uses the non-claiming joinable test (no Idle lease is taken by a count).
			var teamLeadSrc = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(teamLeadSrc, Does.Contain("bool TeamLeadJoinableCount(UnitWposWrapper u) => TeamLeadJoinableShape(u) && PoolLeaseFreeWhenOn(u.Actor);"));
			Assert.That(teamLeadSrc, Does.Contain("bool TeamLeadJoinable(UnitWposWrapper u) => TeamLeadJoinableShape(u) && PoolLeaseOkWhenOn(u.Actor);"));
			Assert.That(pipe, Does.Contain("return !ArmyJoinWaveMinOn || order.AllIn || ArmyTeamPoolWaveMin(order);"));
			Assert.That(pipe, Does.Contain("internal bool ArmyJoinWaveMinOn => ArmyLaunchArbiterOn && Info.TeamJoinWaveMinEnabled && !ablateSqJoinWaveMin.Off(Player, AblationIds.SqJoinWaveMin);"));
		}

		[Test]
		public void JoinPoolCountsCommittedUnitsOnce()
		{
			// Fixture: seats A and B each commit 10 units to the open order (20 committed); seat C has 10 pooled. The team's idle army is 30:
			// 10 would be the pool alone (the old check), 50 would count the committed units twice.
			var (units, value) = TeamLeadCA.JoinPoolTotals(10, 1000, 20, 2000);
			Assert.That(units, Is.EqualTo(30));
			Assert.That(value, Is.EqualTo(3000));
		}

		[Test]
		public void TeamPoolCheckUsesTierBarsAndSoloBotKeepsOldRule()
		{
			var pipe = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");

			// A solo bot (no team) or WAVE-MIN off is true: the old join rule, unchanged.
			Assert.That(pipe, Does.Contain("bool ArmyTeamPoolWaveMin(TeamLeadOrder order)\n\t\t{\n\t\t\tif (!WaveMinActive || teamLeadTeam == null)\n\t\t\t\treturn true;"));

			// With a team, the pool plus the order's committed units is judged against the same tier bars as the wave gate (F1), through the pure helper.
			Assert.That(pipe, Does.Contain("var pool = teamLeadTeam.Pool(World.WorldTick, Info.TeamLeadPoolMaxAgeTicks);"));
			Assert.That(pipe, Does.Contain("var (committedUnits, committedValue) = order.CommittedTotals();"));
			Assert.That(pipe, Does.Contain("var (joinUnits, joinValue) = TeamLeadCA.JoinPoolTotals(pool.Units, pool.Value, committedUnits, committedValue);"));
			Assert.That(pipe, Does.Contain("return ArmyWaveMinGroup(System.Math.Max(unitsHangingAroundTheBase.Count, joinUnits), System.Math.Max(value, joinValue));"));
		}

		[Test]
		public void CloseOrderRepoolsQuietRushSquadsOnDoneOnly()
		{
			var pipe = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			var team = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");

			// Only the two Done reasons record the seq on the team (F2); each seat re-pools its own squads on its squad pass.
			Assert.That(pipe, Does.Contain("if (ArmyRepoolCloseOn && (reason == \"done_spent\" || reason == \"done_max_age\") && teamLeadTeam != null)\n\t\t\t\tteamLeadTeam.RepoolSeq = order.Seq;"));
			Assert.That(team, Does.Contain("if (ArmyRepoolIfClosed(s))\n\t\t\t\treturn true;"));

			// F3: only a quiet Rush squad is dismissed; a squad still fighting keeps its job.
			Assert.That(pipe, Does.Contain("bool ArmyRepoolIfClosed(SquadCA s)"));
			Assert.That(pipe, Does.Contain("|| s.Type != SquadCAType.Rush || !AggTeamIsQuietState(s.FuzzyStateMachine?.CurrentState))"));
			Assert.That(pipe, Does.Contain("DiagnosticSquadEvent(s, \"team_repool\", reason: \"seq=\" + teamLeadTeam.RepoolSeq);"));
		}

		[Test]
		public void RemnantHoldsBelowWaveMinAndAllInIsExempt()
		{
			// part 3 (army_remnant): below the WAVE-MIN bars the remnant holds in place; the all-in order is exempt, as in the join gate.
			var pipe = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(pipe, Does.Contain("if (ArmyRemnantWaveMinOn && !engaged.AllIn && !ArmyWaveMinGroup(s.Units.Count, SquadValueOf(s)))"));
			Assert.That(pipe, Does.Contain("DiagnosticSquadEvent(s, \"army_remnant\", reason: \"hold units=\""));

			// The exit: a remnant that passes the bars (or is not held) reaches the unchanged advance path, so the hold never blocks a full group.
			var hold = pipe.IndexOf("if (ArmyRemnantWaveMinOn && !engaged.AllIn", StringComparison.Ordinal);
			var advance = pipe.IndexOf("if (ArmyFollowOrder(s, engaged) || TeamLeadGoOn(s, s.Units[0].Actor))", StringComparison.Ordinal);
			Assert.That(hold, Is.GreaterThan(0));
			Assert.That(advance, Is.GreaterThan(hold), "the advance path follows the hold gate");
		}

		[Test]
		public void ArrivedValueIsExactWhenMeasuredAndTimeoutRegroupsBelowEngageLine()
		{
			// R16-01 (tl_arrived_exact): the arrived value is the value of the units at the rally; pro rata stays for a report without it.
			var lead = RepoFile(Bots + "BotModuleLogic/TeamLeadCA.cs");
			Assert.That(lead, Does.Contain("arrivedExact >= 0 ? arrivedExact : arrivedUnits < 0 ? (arrived ? value : 0)"));
			var team = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(team, Does.Contain("var arrivedExact = TeamLeadArrivedExactOn && TeamLeadJoinMergeOn"));
			Assert.That(team, Does.Contain("Sum(u => (long)UnitValue(u.Actor))"));

			// R16-02 (tl_timeout_engage): the bar timeout re-evaluates the engage line; the all-in order keeps its exception.
			Assert.That(team, Does.Contain("if (TeamTimeoutEngageOn && !order.AllIn && TeamLeadEngageHeld(order, value, now))"));
			Assert.That(team, Does.Contain("DiagnosticTeamEvent(\"team_timeout_hold\", \"seq=\" + order.Seq + \" why=engage_line"));
		}

		[Test]
		public void PincerSkipsHaveDevReasons()
		{
			// R16-08 (DEV telemetry): the silent returns of the arm test and the timeout entry path each name their reason.
			var pincer = RepoFile(Bots + "SquadManagerBotModuleCA.PincerPush.cs");
			Assert.That(pincer, Does.Contain("why=state path=push"));
			Assert.That(pincer, Does.Contain("why=blob path=push"));
			Assert.That(pincer, Does.Contain("why=near_target path=push"));
			var team = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(team, Does.Contain("why=timeout_path arrived="));
		}

		[Test]
		public void RowsHaveAblationIdsAndDefaultOff()
		{
			var ids = RepoFile(Bots + "BotModuleLogic/AblationIds.Squad02Pipeline.cs");
			Assert.That(ids, Does.Contain("public const string SqJoinWaveMin = \"sq_join_wave_min\";"));
			Assert.That(ids, Does.Contain("public const string SqRepoolClose = \"sq_repool_close\";"));
			Assert.That(ids, Does.Contain("public const string ArmyRemnant = \"army_remnant\";"));
			Assert.That(ids, Does.Contain("public const string TlArrivedExact = \"tl_arrived_exact\";"));
			Assert.That(ids, Does.Contain("public const string TlTimeoutEngage = \"tl_timeout_engage\";"));

			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.Pipeline02.cs");
			Assert.That(info, Does.Contain("public readonly bool TeamJoinWaveMinEnabled = false;"));
			Assert.That(info, Does.Contain("public readonly bool TeamRepoolOnCloseEnabled = false;"));
			Assert.That(info, Does.Contain("public readonly bool TeamRemnantWaveMinEnabled = false;"));
			Assert.That(info, Does.Contain("public readonly bool TeamArrivedExact = false;"));
			Assert.That(info, Does.Contain("public readonly bool TeamTimeoutEngage = false;"));
		}

		[Test]
		public void PersonalityBlocksArmAllRows()
		{
			// Six personality blocks carry every row, the same count as SquadPipeline02Enabled; classic has no pipeline and stays untouched.
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			foreach (var row in new[] { "TeamJoinWaveMinEnabled", "TeamRepoolOnCloseEnabled", "TeamRemnantWaveMinEnabled", "TeamArrivedExact", "TeamTimeoutEngage" })
				Assert.That(Regex.Matches(yaml, "\n\t\t" + row + ": true").Count, Is.EqualTo(6), row);
		}

		[Test]
		public void IncrementSpecCarriesAllRows()
		{
			var spec = RepoFile("tools/ai/increment_switches.yaml");

			// Class rows (the loader requires one per group): the holds are restraint; the exact measure is a capability.
			Assert.That(spec, Does.Contain("\n  sq_join_wave_min: restraint  #"));
			Assert.That(spec, Does.Contain("\n  sq_repool_close: restraint  #"));
			Assert.That(spec, Does.Contain("\n  army_remnant: restraint  #"));
			Assert.That(spec, Does.Contain("\n  tl_arrived_exact: capability  #"));
			Assert.That(spec, Does.Contain("\n  tl_timeout_engage: restraint  #"));

			// Group patches set the same switch the personality blocks arm.
			Assert.That(spec, Does.Contain("\n  sq_join_wave_min:  # TRICKLE-FIX-01"));
			Assert.That(spec, Does.Contain("\n  sq_repool_close:  # TRICKLE-FIX-01"));
			Assert.That(spec, Does.Contain("\n  army_remnant:  # TRICKLE-FIX-01"));
			Assert.That(spec, Does.Contain("\n  tl_arrived_exact:  # TRICKLE-FIX-01"));
			Assert.That(spec, Does.Contain("\n  tl_timeout_engage:  # TRICKLE-FIX-01"));
			Assert.That(spec, Does.Contain("    SquadManagerBotModuleCA:\n      TeamJoinWaveMinEnabled: true\n"));
			Assert.That(spec, Does.Contain("    SquadManagerBotModuleCA:\n      TeamRepoolOnCloseEnabled: true\n"));
			Assert.That(spec, Does.Contain("    SquadManagerBotModuleCA:\n      TeamRemnantWaveMinEnabled: true\n"));
			Assert.That(spec, Does.Contain("    SquadManagerBotModuleCA:\n      TeamArrivedExact: true\n"));
			Assert.That(spec, Does.Contain("    SquadManagerBotModuleCA:\n      TeamTimeoutEngage: true\n"));
		}
	}
}
