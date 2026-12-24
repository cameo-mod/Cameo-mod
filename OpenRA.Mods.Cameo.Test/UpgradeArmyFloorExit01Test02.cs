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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PROD-FIX-02 D (research 13 A7; row upg_army_floor_exit_01; knob ub.upg_army_floor_max_hold rank 331). The UPGRADE-GATE-01 army floor gets a time exit
	// (ONE paid start after the learned limit, then the timer restarts) and never holds an item that unlocks a unit, building or support power. The pure parts
	// are tested directly, the glue by source pins (no headless world fixture).
	[TestFixture]
	public sealed class UpgradeArmyFloorExit01Test02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Dir = "mods/CA/Traits/BotModules/";

		[Test]
		public void TheHoldExpiresAfterTheLimitAndOnlyWhileAHoldRuns()
		{
			Assert.That(UpgradeArmyFloorExitCA.HoldExpired(-1, 100000, 4500), Is.False, "no hold running");
			Assert.That(UpgradeArmyFloorExitCA.HoldExpired(1000, 5499, 4500), Is.False);
			Assert.That(UpgradeArmyFloorExitCA.HoldExpired(1000, 5500, 4500), Is.True);
			Assert.That(UpgradeArmyFloorExitCA.HoldExpired(1000, 1000, -5), Is.True, "a negative limit counts as 0");
		}

		[Test]
		public void APrerequisiteTokenIsARequirementUnlessNegated()
		{
			Assert.That(UpgradeArmyFloorExitCA.RequiredToken("techcenter"), Is.EqualTo("techcenter"));
			Assert.That(UpgradeArmyFloorExitCA.RequiredToken("~vehicles.allies"), Is.EqualTo("vehicles.allies"));
			Assert.That(UpgradeArmyFloorExitCA.RequiredToken("!upgrade.done"), Is.Null, "providing a negated token unlocks nothing");
			Assert.That(UpgradeArmyFloorExitCA.RequiredToken(""), Is.Null);
			Assert.That(UpgradeArmyFloorExitCA.RequiredToken(null), Is.Null);
		}

		[Test]
		public void AnItemUnlocksWhenOneProvidedTokenIsRequired()
		{
			var required = new HashSet<string>(StringComparer.Ordinal) { "upgrade.tier3", "radar" };
			Assert.That(UpgradeArmyFloorExitCA.Unlocks(new[] { "upgrade.armor", "upgrade.tier3" }, required), Is.True);
			Assert.That(UpgradeArmyFloorExitCA.Unlocks(new[] { "upgrade.armor" }, required), Is.False, "a stat boost only: GrantConditionOnPrerequisite is no Buildable prerequisite");
			Assert.That(UpgradeArmyFloorExitCA.Unlocks(Array.Empty<string>(), required), Is.False);
			Assert.That(UpgradeArmyFloorExitCA.Unlocks(null, required), Is.False);
		}

		[Test]
		public void TheExitOnlyChangesAnArmyFloorVerdictAndKeepsTheLaterLegs()
		{
			var exit = Source(Dir + "UnitBuilderBotModuleCA.UpgradeArmyFloorExit.cs");
			Assert.That(exit, Does.Contain("if (verdict != UpgradeGateCA.ArmyFloor || !UpgradeArmyFloorExitOn)\n\t\t\t\treturn verdict;"), "one at a time and army_unmeasured stay");
			Assert.That(exit, Does.Contain("return UpgradeGateCA.Verdict(cost, upgradeGatePaidInFlight, false, false, 0, 0, upgradeGateAffordable);"), "the cash leg still applies");

			// the re-judged verdict: with the army leg skipped the item is open or cash-held, never army-held
			Assert.That(UpgradeGateCA.Verdict(1500, 0, false, false, 0, 0, 2000), Is.EqualTo(UpgradeGateCA.Open));
			Assert.That(UpgradeGateCA.Verdict(1500, 0, false, false, 0, 0, 1000), Is.EqualTo(UpgradeGateCA.CashFloor));
			Assert.That(UpgradeGateCA.Verdict(1500, 0, true, true, 100, 3000, 2000), Is.EqualTo(UpgradeGateCA.ArmyFloor), "without the exit the floor holds");
		}

		[Test]
		public void TheTimerRestartsOnAPaidStartAndWhenTheArmyIsBack()
		{
			var exit = Source(Dir + "UnitBuilderBotModuleCA.UpgradeArmyFloorExit.cs");
			Assert.That(exit, Does.Contain("if (upgradeArmyFloorHeldSince < 0)\n\t\t\t\tupgradeArmyFloorHeldSince = world.WorldTick;"));
			Assert.That(exit, Does.Contain("if (upgradeGateArmyMeasured && upgradeGateArmyValue >= Math.Max(0, upgradeGateArmyFloor))\n\t\t\t\tupgradeArmyFloorHeldSince = -1;"));
			Assert.That(exit, Does.Contain("string UpgradeArmyFloorExitStarted(string name)\n\t\t{\n\t\t\tupgradeArmyFloorHeldSince = -1;"));
			Assert.That(exit, Does.Contain("\"ub.upg_army_floor_max_hold\", Info.UpgradeArmyFloorMaxHoldTicks,\n\t\t\t\t\tUpgradeArmyFloorMaxHoldMin, UpgradeArmyFloorMaxHoldMax);"));

			var gate = Source(Dir + "UnitBuilderBotModuleCA.UpgradeGate.cs");
			Assert.That(gate, Does.Contain("verdict = UpgradeArmyFloorExit(verdict, name, cost);\n#if CAMEO_DEV_LOGGING\n\t\t\tif (DecisionLogOn)\n\t\t\t\tserviceVerdict = verdict;\n#endif\n\t\t\tif (verdict == UpgradeGateCA.Open)"));
			Assert.That(gate, Does.Contain("UpgradeArmyFloorExitBegin(upgradeGateKnobsTick == now);"));
			Assert.That(gate, Does.Contain("NoteUpgradeGate(\"buy\", name, cost);"), "a buy is still written every time");
			Assert.That(gate, Does.Contain("NoteUpgradeGate(\"waive_\", name, cost, waiver);"));
		}

		[Test]
		public void TheUnlockSetComesFromTheRulesAndSkipsUpgradeChains()
		{
			var exit = Source(Dir + "UnitBuilderBotModuleCA.UpgradeArmyFloorExit.cs");
			Assert.That(exit, Does.Contain("if (buildable.Queue.All(q => Array.IndexOf(Info.UpgradeServiceQueues, q) >= 0))\n\t\t\t\t\t\tcontinue;"),
				"an upgrade that only unlocks the next upgrade of a chain is no unlock");
			Assert.That(exit, Does.Contain("foreach (var power in actor.TraitInfos<SupportPowerInfo>())"));
			Assert.That(exit, Does.Contain("info.TraitInfos<ITechTreePrerequisiteInfo>().SelectMany(p => p.Prerequisites(info))"));
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.cs"), Does.Contain("if (Info.UpgradeService || Info.UpgradeArmyFloorExit)\n\t\t\t\tUpgradeUnlockRequired();"),
				"the rules scan runs at module creation, not mid-game (USER perf rule, Fable N4)");
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedInTheGenericBlock()
		{
			var info = new UnitBuilderBotModuleCAInfo();
			Assert.That(info.UpgradeArmyFloorExit, Is.False);
			Assert.That(info.UpgradeArmyFloorMaxHoldTicks, Is.EqualTo(4500));
			Assert.That(AblationIds.UpgradeArmyFloorExit01, Is.EqualTo("upg_army_floor_exit_01"));
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.UpgradeArmyFloorExit.cs"),
				Does.Contain("!ablateUpgradeArmyFloorExit.Off(player, AblationIds.UpgradeArmyFloorExit01)"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tUpgradeGateArmyFloor: 3000\n"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tUpgradeArmyFloorExit: true\n"));
		}
	}
}
