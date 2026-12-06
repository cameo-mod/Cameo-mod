#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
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
	// W1-LOG-01: the team order lifecycle and the WAVE-MIN state as decision-log rows (observation only).
	[TestFixture]
	public sealed class W1TeamDecisionLogTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Rows() => Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TeamDecisionLog.cs");

		[Test]
		public void TheLifecycleEventsAreRowsAndTheLogGatesThemFirst()
		{
			var src = Rows();
			foreach (var evt in new[] { "team_order", "team_push", "team_cancel", "team_done", "team_handover", "team_engaged" })
				Assert.That(src, Does.Contain("\"" + evt + "\""), evt);

			var note = src.Substring(src.IndexOf("void TeamDecisionNote(", StringComparison.Ordinal));
			Assert.That(note, Does.Contain("if (!DecisionLogOn || !TeamDecisionEvent(evt) || teamDecisionRows >= TeamDecisionRowCap)"), "off = nothing built, nothing queued");
			Assert.That(note, Does.Contain("decisionHub.Decisions.Commit("));
		}

		[Test]
		public void TheEveryEventPathReachesTheRowsThroughDiagnosticTeamEvent()
		{
			var team = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TeamLead.cs");
			var at = team.IndexOf("void DiagnosticTeamEvent(", StringComparison.Ordinal);
			var body = team.Substring(at, 400);
			Assert.That(body, Does.Contain("TeamDecisionNote(evt, reason);"));
			Assert.That(body.IndexOf("TeamDecisionNote(", StringComparison.Ordinal), Is.LessThan(body.IndexOf("var w = DiagnosticWriter;", StringComparison.Ordinal)),
				"the decision row does not depend on the DEV passive writer");
		}

		[Test]
		public void TheWaveMinStateRowHasTheFieldsTheLeaderAsked()
		{
			var src = Rows();
			foreach (var key in new[] { "idle_pool", "joinable", "min_units", "min_value", "order_open", "order_age", "order_push_age", "order_phase", "team_engaged", "is_leader", "arbiter" })
				Assert.That(src, Does.Contain("\"" + key + "\""), key);

			var log = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.DecisionLog.cs");
			Assert.That(log, Does.Contain("DescribeWaveMinState(sink, tick);"));
		}

		[Test]
		public void TheTeamLeadHoldRowSaysWhichBranchHeldTheWaveAndStaysReadOnly()
		{
			var log = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.DecisionLog.cs");
			var note = log.Substring(log.IndexOf("void NoteAttack(", StringComparison.Ordinal), 900);
			Assert.That(note, Does.Contain("if (reason == \"team_lead_hold\")"));
			Assert.That(note, Does.Contain("line.Str(\"why\", TeamHoldWhy());"));

			var src = Rows();
			var why = src.Substring(src.IndexOf("string TeamHoldWhy()", StringComparison.Ordinal), 1000);
			foreach (var branch in new[] { "arbiter_no_team_lead", "arbiter_no_open_order", "arbiter_initial_delay", "arbiter_pushed_below_wave_min", "arbiter_below_join_floor",
				"leader_below_min_units", "follower_no_order", "follower_below_join_min" })
				Assert.That(why, Does.Contain("\"" + branch + "\""), branch);

			Assert.That(why, Does.Not.Contain("ArmyMayJoin("), "it mirrors the branches instead of calling the method");
			Assert.That(why, Does.Not.Contain("TeamLeadHoldsLaunch("));
		}

		[Test]
		public void TheStateRowOnlyReadsAndNeverCallsAMutatingHelper()
		{
			var src = Rows();
			var state = src.Substring(src.IndexOf("void DescribeWaveMinState(", StringComparison.Ordinal));
			Assert.That(state, Does.Not.Contain("EngagedTotals("), "it prunes the order's reports");
			Assert.That(state, Does.Not.Contain("Prune("));
			Assert.That(state, Does.Not.Contain("teamLeadTeam.Pool("), "the team pool read ages entries");
		}
	}
}
