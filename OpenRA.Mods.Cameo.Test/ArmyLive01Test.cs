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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// ARMY-LIVE-01 (CHATGPT_PLAYTEST_20261209_TRIAGE_01 row 1, playtest 12-09: a solo bot held its army; the arbiter stays). Slice A: the leader's
	/// TeamLeadPublish names why it opened no order in a change-only tl_publish decision row, behind its own switch and DEV row.
	/// </summary>
	[TestFixture]
	public class ArmyLive01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		static string Between(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text[a..b];
		}

		[Test]
		public void SliceAHasItsOwnSwitchOffInCodeAndItsOwnRow()
		{
			Assert.That(AblationIds.ArmyLivePublishWhy, Is.EqualTo("al_publish_why"));
			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.ArmyLive.cs");
			Assert.That(info, Does.Contain("public readonly bool ArmyLivePublishWhy = false;"));
			var module = RepoFile(Bots + "SquadManagerBotModuleCA.ArmyLive.cs");
			Assert.That(module, Does.Contain("internal bool ArmyLivePublishWhyOn => Info.ArmyLivePublishWhy && !IsTraitDisabled && !ablateAlPublishWhy.Off(Player, AblationIds.ArmyLivePublishWhy);"));
		}

		[Test]
		public void SliceAIsArmedNextToTheTargetPrioRowsOfTheSixGenericBlocks()
		{
			// Sonnet N3 (arm-all convention): armed in the generic personality blocks; it writes only with the opt-in decision log.
			var yaml = RepoFile("mods/cameo/ai/ai.yaml").Replace("\r\n", "\n");
			Assert.That(yaml.Split("\t\tTargetPrioFocusProtection: true\n\t\t# ARMY-LIVE-01 slice A (row al_publish_why)").Length - 1, Is.EqualTo(6));
			Assert.That(yaml.Split("\t\tArmyLivePublishWhy: true\n").Length - 1, Is.EqualTo(6));
		}

		[Test]
		public void TheRowIsFreeWithTheDecisionLogOffAndChangeOnly()
		{
			var module = RepoFile(Bots + "SquadManagerBotModuleCA.ArmyLive.cs");
			var body = Between(module, "void ArmyLivePublishWhy(", "decisionHub.Decisions.Commit(");
			Assert.That(body.IndexOf("if (!DecisionLogOn || !ArmyLivePublishWhyOn)", StringComparison.Ordinal), Is.GreaterThan(0), "the first test, before any string work");
			Assert.That(body, Does.Contain("if (alPublishWhyRows >= AlPublishWhyMaxRows || (why == alPublishWhyLast && now - alPublishWhyTick < AlPublishWhyHeartbeatTicks))"),
				"a new reason at once, the same one after the heartbeat, a row cap (folded from Haiku 367cc6171)");
			Assert.That(module, Does.Contain("const int AlPublishWhyHeartbeatTicks = 300;"));
			Assert.That(module, Does.Contain("const int AlPublishWhyMaxRows = 2000;"));
			Assert.That(module, Does.Contain(".Str(\"topic\", \"tl_publish\")"));
		}

		[Test]
		public void EveryReturnOfThePublishNamesItsReasonAndNoDecisionChanges()
		{
			var team = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var publish = Between(team, "void TeamLeadPublish(TeamLeadTeam team, int now)", "void TeamLeadPromoteRally(");
			foreach (var why in new[] { "rally_open", "published_promote", "initial_delay", "order_open", "republish_hold", "rally_floor", "below_bars_units", "below_bars_value", "cadence_wait", "no_target", "published_rally", "published" })
				Assert.That(publish, Does.Contain("\"" + why + "\""), why);

			// The old guards are intact (the rows are calls next to them, never a new condition on the decision).
			Assert.That(publish, Does.Contain("if (TeamLeadGraceRallyOn && TeamLeadCA.RepublishHeld(now, team.LastCancelTick, Info.TeamLeadRepublishHoldTicks))\n\t\t\t\treturn;"));
			Assert.That(publish, Does.Contain("teamLeadAllInPicking = false;\n\t\t\tStalemateScoutIdle(picked, now, allIn != null, blob.Units, blob.Value);\n\t\t\tif (!picked)\n\t\t\t\treturn;"));
			Assert.That(publish, Does.Contain("var order = TeamLeadIssue(home, target, targetId, now);\n\t\t\tStalemateScoutPublished(order, targetId, target, now);"));
			Assert.That(publish, Does.Contain("if (why == TeamLeadCA.PublishWhy.None)\n\t\t\t{\n\t\t\t\tif (!rallyFloor)\n\t\t\t\t\tArmyLivePublishWhy(ready ? \"cadence_wait\""));
			Assert.That(publish, Does.Contain("ArmyLivePublishWhy(\"rally_floor\", now, blob.Units, blob.Value, minUnits, minValue);"), "Sonnet N1: the floor's own blob and bars");
			Assert.That(publish, Does.Contain("if (DecisionLogOn && ArmyLivePublishWhyOn && TeamLeadGraceRallyOn && TeamLeadCA.RepublishHeld("), "Sonnet N2: nothing evaluated with the log off");
			Assert.That(publish, Does.Contain("readyBlob.Units < System.Math.Max(System.Math.Max(1, Info.TeamLeadJoinMinUnits), barUnits) ? \"below_bars_units\" : \"below_bars_value\""),
				"the units bar of BlobReady, else the value bar");
		}
	}
}
