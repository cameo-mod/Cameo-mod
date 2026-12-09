#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ARMY-BLOB-01 F1c (row tl_blob_all): the quiet guard above its floor and idle raiders join the blob before it engages.</summary>
	[TestFixture]
	public sealed class ArmyBlob01cTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		[Test]
		public void F1cIsOffInCodeAndArmedInTheSixGenericBlocks()
		{
			Assert.That(AblationIds.TeamLeadBlobAll, Is.EqualTo("tl_blob_all"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs"), Does.Contain("public readonly bool TeamLeadBlobAll = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tTeamLeadBlobAll: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs"),
				Does.Contain("internal bool TeamLeadBlobAllOn => TeamLeadOn && Info.TeamLeadBlobAll && !ablateTlBlobAll.Off(Player, AblationIds.TeamLeadBlobAll);"));
		}

		[Test]
		public void TheQuietGuardSendsEveryJoinableUnitButTheFloorStillKeepsItsMinimum()
		{
			var lend = Source(Bots + "SquadManagerBotModuleCA.GuardLend.cs");
			var late = lend.IndexOf("lend = LatePushLend(guard, lend);", StringComparison.Ordinal);
			var all = lend.IndexOf("if (TeamLeadBlobAllOn && GuardFloorOn)\n\t\t\t\tlend = armyGuardLend.Count;", StringComparison.Ordinal);
			var floor = lend.IndexOf("if (GuardFloorOn)\n\t\t\t\tlend = GuardFloorLend(guard, lend);", StringComparison.Ordinal);
			Assert.That(late, Is.GreaterThan(0));
			Assert.That(all, Is.GreaterThan(late), "after the ordinary share and the late-push commit");
			Assert.That(floor, Is.GreaterThan(all), "the floor narrows the whole guard: the learned minimum stays home");
			Assert.That(lend, Does.Contain("if (!ArmyGuardLendOn || order.Pushed || ArmyGuardLentFor(order) || !ArmyGuardPick(out var guard))"), "only before the push");
		}

		[Test]
		public void AnIdleRaiderJoinsOnlyAGatheringOrderAndAMarchingOneKeepsRaiding()
		{
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var recall = lead.IndexOf("DiagnosticSquadEvent(s, \"team_join\", reason: \"raider_recall seq=\" + recalled.Seq);", StringComparison.Ordinal);
			var join = lead.IndexOf("if (TeamLeadBlobAllOn && TeamLeadQuietRaider(s) && TeamLeadOpenOrder() is { Pushed: false } gathering)\n\t\t\t{\n\t\t\t\tDiagnosticSquadEvent(s, \"team_join\", reason: \"blob_all seq=\" + gathering.Seq);\n" +
				"\t\t\t\ts.FuzzyStateMachine.ChangeState(s, new TeamLeadGatherStateCA(gathering), false);\n\t\t\t\treturn true;\n\t\t\t}", StringComparison.Ordinal);
			var joint = lead.IndexOf("if (s.IsValid && s.Type is SquadCAType.Guerrilla or SquadCAType.Harass && TeamLeadJointHarassOn)", StringComparison.Ordinal);
			Assert.That(recall, Is.GreaterThan(0));
			Assert.That(join, Is.GreaterThan(recall), "after the late recall");
			Assert.That(joint, Is.GreaterThan(join), "before the joint harass group takes the squad");
			Assert.That(lead.IndexOf("if (s.PressureHeld)\n\t\t\t\treturn true;", StringComparison.Ordinal), Is.LessThan(join), "a pressure play answers to the director first");

			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("if (!s.IsValid || s.Type is not (SquadCAType.Guerrilla or SquadCAType.Harass) || s.IsHunting\n" +
				"\t\t\t\t|| ReferenceEquals(s, stalemateSquad) || s.M13Response || ReferenceEquals(s, m13IntentSquad) || ReferenceEquals(s, m13ResponseSquad))\n\t\t\t\treturn false;\n\n" +
				"\t\t\treturn AggTeamIsQuietState(s.FuzzyStateMachine?.CurrentState) && !AggTeamSquadDefends(s);"), "idle only: a marching or fighting raider is not quiet");
		}
	}
}
