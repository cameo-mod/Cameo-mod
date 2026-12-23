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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>SMART-B1-DEFENCE-WON-01: the counter-attack after a won defence. The rule and the kill ledger are pure; the wiring, the switch and the rows are pinned as text.</summary>
	[TestFixture]
	public class DefenceWon01Test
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

		static int Count(string text, string part) => text.Split(new[] { part }, StringSplitOptions.None).Length - 1;

		[Test]
		public void TheDefenceIsWonOnlyAfterTheAlarmWithEnoughSeenDestroyedAndTheArmyToFollow()
		{
			Assert.That(AllInAhead.DefenceWon(false, false, 3000, 3000, 1500, 1000, 150), Is.True, "exactly the bar and exactly the ratio");
			Assert.That(AllInAhead.DefenceWon(false, false, 2999, 3000, 1500, 1000, 150), Is.False, "too little destroyed");
			Assert.That(AllInAhead.DefenceWon(false, false, 3000, 3000, 1499, 1000, 150), Is.False, "the army is too small for who left");
			Assert.That(AllInAhead.DefenceWon(true, false, 3000, 3000, 1500, 1000, 150), Is.False, "a new alarm: the defence is not over");
			Assert.That(AllInAhead.DefenceWon(false, true, 3000, 3000, 1500, 1000, 150), Is.False, "an armed enemy is still seen there");
			Assert.That(AllInAhead.DefenceWon(false, false, 3000, 3000, 1, 0, 150), Is.True, "nobody left");
			Assert.That(AllInAhead.DefenceWon(false, false, 3000, 3000, 0, 0, 150), Is.False, "no own army");
			Assert.That(AllInAhead.DefenceWon(false, false, 0, 0, 1500, 0, 150), Is.False, "nothing seen destroyed is never a win");
			Assert.That(AllInAhead.DefenceWon(false, false, 3000, 3000, 1500, 0, 0), Is.False, "a percent of 0 = off");
		}

		[Test]
		public void TheKillLedgerKeepsOnlyTheWindow()
		{
			var ledger = new DefenceWonLedger();
			Assert.That(ledger.Destroyed(0, 1500), Is.EqualTo(0));
			ledger.Kill(0, 1000);
			ledger.Kill(1000, 2000);
			ledger.Kill(1000, 0);
			Assert.That(ledger.Destroyed(1000, 1500), Is.EqualTo(3000));
			Assert.That(ledger.Destroyed(1500, 1500), Is.EqualTo(2000), "the first kill left the window");
			Assert.That(ledger.Destroyed(2500, 1500), Is.EqualTo(0));
			ledger.Kill(2500, 500);
			ledger.Clear();
			Assert.That(ledger.Destroyed(2500, 1500), Is.EqualTo(0));
		}

		[Test]
		public void TheReasonIsAnAheadReasonAndTheStartValuesLieInTheirClamps()
		{
			Assert.That(AllInAhead.WhyDefenceWon, Is.EqualTo("ahead_defence_won"));
			Assert.That(AllInAhead.IsAheadWhy(AllInAhead.WhyDefenceWon), Is.True, "the de-escalation may end it");
			Assert.That(AllInAhead.Names, Does.Not.Contain(AllInAhead.WhyDefenceWon), "not one of the nine triggers");
			Assert.That(new[] { AllInAhead.DefenceWonKillPrior, AllInAhead.DefenceWonKillMin, AllInAhead.DefenceWonKillMax }, Is.EqualTo(new[] { 3000, 500, 20000 }));
			Assert.That(new[] { AllInAhead.DefenceWonRatioPrior, AllInAhead.DefenceWonRatioMin, AllInAhead.DefenceWonRatioMax }, Is.EqualTo(new[] { 150, 100, 400 }));
			Assert.That(new[] { AllInAhead.DefenceWonWindowPrior, AllInAhead.DefenceWonWindowMin, AllInAhead.DefenceWonWindowMax }, Is.EqualTo(new[] { 1500, 250, 4500 }));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInTheSixBlocksAndTheThreeValuesAreHeld()
		{
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCAInfo.DefenceWon.cs"), Does.Contain("public readonly bool ArmyAheadDefenceWonEnabled = false;"));
			Assert.That(RepoFile(Bots + "BotModuleLogic/AblationIds.DefenceWon.cs"), Does.Contain("= \"sq_ahead_defence_won\";"));
			var ai = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Count(ai, "\t\tArmyAheadDefenceWonEnabled: true\n"), Is.EqualTo(Count(ai, "\t\tArmyAheadEnabled: true\n")).And.EqualTo(6));

			var registry = RepoFile("tools/ai/learnables.yaml");
			foreach (var key in new[] { AllInAhead.DefenceWonKillKnob, AllInAhead.DefenceWonRatioKnob, AllInAhead.DefenceWonWindowKnob })
			{
				var start = registry.IndexOf("\n    " + key + ":\n", StringComparison.Ordinal);
				Assert.That(start, Is.GreaterThan(0), key);
				var end = registry.IndexOf("activation_note:", start, StringComparison.Ordinal);
				Assert.That(registry.Substring(start, end - start), Does.Contain("\n        state: frozen_until_training_gate\n"), key);
			}
		}

		[Test]
		public void TheWiringIsBehindTheSwitchAndReadsOnlyWhatIsSeen()
		{
			var wiring = RepoFile(Bots + "SquadManagerBotModuleCA.DefenceWon.cs");
			Assert.That(wiring, Does.Contain("bool DefenceWonOn => ArmyAheadOn && Info.ArmyAheadDefenceWonEnabled && !ablateDefenceWon.Off(Player, AblationIds.SqAheadDefenceWon);"));
			Assert.That(wiring, Does.Contain("if (!TeamLeadIsLeader || !DefenceWonOn)\n\t\t\t\treturn;"));
			Assert.That(wiring, Does.Contain("if (!DefenceWonOn || defenceWonSeq >= 0 || teamLeadTeam == null)\n\t\t\t\treturn null;"));
			Assert.That(wiring, Does.Contain("foreach (var a in VisibleEnemiesNear(defenceWonBase, radius))"), "the enemies it sees, nothing else");
			Assert.That(wiring, Does.Contain("if (seen.Tick != previous)\n\t\t\t\t\tcontinue;"), "only an enemy seen at the look before is read");
			Assert.That(wiring, Does.Contain("if (!Player.Shroud.IsVisible(seen.Pos))\n\t\t\t\t\t\tcontinue;"), "a death counts only where it is seen");
			Assert.That(wiring, Does.Contain("if (defenceWonLookTick >= 0 && now - defenceWonLookTick < DefenceWonLookTicks)\n\t\t\t\treturn;"), "a look every few ticks, not every tick");
			Assert.That(wiring, Does.Not.Contain("Enemy.IsDead"), "no death is read out of sight");
			Assert.That(wiring, Does.Contain("if (DefenceWonHomeAlarm())\n\t\t\t{\n\t\t\t\tAheadRecord(\"all_in_ahead_end\""), "a new home alarm ends the all-in");
			Assert.That(wiring, Does.Contain("counter.ClearAllIn();"));
			foreach (var banned in new[] { "FindActors", "World.Actors", "ActorsWithTrait", "ActorsHavingTrait", "Random" })
				Assert.That(wiring, Does.Not.Contain(banned), banned);

			var squad = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(Count(squad, "DefenceWonWatch();"), Is.EqualTo(1));
			var lead = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("open.MarkAllIn(allIn);\n\t\t\t\tDefenceWonAim(open);"));
			Assert.That(lead, Does.Contain("DefenceWonAim(why == TeamLeadCA.PublishWhy.Ready ? allIn : null, ref picked, ref target, ref targetId);"));
			var ahead = RepoFile(Bots + "SquadManagerBotModuleCA.AllInAhead.cs");
			Assert.That(ahead, Does.Contain("var won = DefenceWonWhy(now);"));
		}

		[Test]
		public void NoLaunchBarIsTouched()
		{
			var wiring = RepoFile(Bots + "SquadManagerBotModuleCA.DefenceWon.cs");
			foreach (var bar in new[] { "WaveMin", "LatePushBars", "BlobReady", "TeamLeadIssue" })
				Assert.That(wiring.Contains(bar, StringComparison.Ordinal), Is.False, bar);

			Assert.That(wiring.Split('\n').Count(line => line.Contains("MarkAllIn", StringComparison.Ordinal)), Is.EqualTo(0), "only the publish pass marks an order");
		}
	}
}
