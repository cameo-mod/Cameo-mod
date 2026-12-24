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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BWM step 5 slice 6: S6-1 (fog_defence_target armed for the generic bot) and S6-4 (row fog_defence_centre: the defence centre is the damaged own actor's position, the attacker's only while it is
	// visible; one helper for the centre and the protection squad's target). The pick rule is pure; the wiring is pinned on source.
	[TestFixture]
	public sealed class DefenceCentreTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		[Test]
		public void ASeenAttackerSetsTheCentreAtItselfAnUnseenOneAtTheVictim()
		{
			var victim = new CPos(10, 10);
			var attacker = new CPos(40, 3);
			Assert.That(DefenceCentreCA.Pick(true, victim, attacker), Is.EqualTo(attacker), "the human sees the attacker: its position is allowed");
			Assert.That(DefenceCentreCA.Pick(false, victim, attacker), Is.EqualTo(victim), "the human only sees 'under attack' at the victim");
		}

		[Test]
		public void BothHitSitesAndTheProtectionTargetUseTheOneHelper()
		{
			var squad = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(squad, Does.Contain("DefenceCentreCA.CentreFor(FogDefenceCentreOn, self, e.Attacker, Player) is { } centre"));
			Assert.That(squad, Does.Contain("? (DefenceCentreCA.AttackerSeen(attacker, Player) ? attacker : null)"), "ProtectOwn follows the same visibility test");
			Assert.That(squad, Does.Contain("bool FogDefenceCentreOn => Info.FogHonestDefenceCentre && !ablateFogDefenceCentre.Off(Player, AblationIds.FogDefenceCentre);"));
			Assert.That(squad, Does.Not.Contain("n.UpdatedDefenseCenter(e.Attacker.Location)"), "no direct attacker position is left");

			var builder = Source(Bots + "BaseBuilderBotModuleCA.cs");
			Assert.That(builder, Does.Contain("DefenceCentreCA.CentreFor(FogDefenceCentreOn, self, e.Attacker, player) is { } centre"));
			Assert.That(builder, Does.Contain("bool FogDefenceCentreOn => Info.FogHonestDefenceCentre && switchesActive && !ablateFogDefenceCentre.Off(player, AblationIds.FogDefenceCentre);"));
			Assert.That(builder, Does.Not.Contain("n.UpdatedDefenseCenter(e.Attacker.Location)"));
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedOnlyForTheGenericBlocks()
		{
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.FogDefenceCentre.cs"), Does.Contain("public readonly bool FogHonestDefenceCentre = false;"));
			Assert.That(Source(Bots + "BaseBuilderBotModuleCA.cs"), Does.Contain("public readonly bool FogHonestDefenceCentre = false;"));
			Assert.That(Source(Bots + "BotModuleLogic/AblationIds.FogDefenceCentre.cs"), Does.Contain("FogDefenceCentre = \"fog_defence_centre\""));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("FogHonestDefenceCentre: true").Length - 1, Is.EqualTo(7), "six generic squad managers and the generic base builder; classic keeps the old rule");
			var classic = yaml.Substring(yaml.IndexOf("SquadManagerBotModuleCA@classic:", StringComparison.Ordinal));
			Assert.That(classic.Substring(0, classic.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal)), Does.Not.Contain("FogHonestDefenceCentre"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  fog_defence_centre: capability"));
			Assert.That(switches, Does.Contain("\n  fog_defence_centre:                #"));
		}

		[Test]
		public void TheDefenceTargetFogRowIsArmedForTheGenericBot()
		{
			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("\t\tFogObservedDefenceTarget: true\n"), "S6-1: armed (Orchestrator 2026-12-19); the RC1 off ruling is over");
			Assert.That(yaml, Does.Not.Contain("FogObservedDefenceTarget: false"));
		}
	}
}
