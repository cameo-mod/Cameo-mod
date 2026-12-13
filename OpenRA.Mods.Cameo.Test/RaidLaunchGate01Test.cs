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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// RL_launch_gate (RCA_NO_WAVE_FRONTRUNNER_01 1674ae9a item 3; row raid_launch_gate): the pure decision of the guerrilla launch safety gate (unknown passes,
	/// below a threshold holds, the thresholds clamp, the path threat is value-scaled) and the source pins of the switch, its arming, its own row, the learned
	/// priors and the gate's place before the Guerrilla L09/L10 launches. Written while gate 3 runs; not run.
	/// </summary>
	[TestFixture]
	public class RaidLaunchGate01Test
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

		static int Count(string text, string literal) => Regex.Matches(text, Regex.Escape(literal)).Count;

		[Test]
		public void UnknownThreatPasses()
		{
			Assert.That(RaidLaunchGate.Launch(1500, 0, 0, 1000, 500), Is.True, "nothing remembered = launch (early pressure)");
			Assert.That(RaidLaunchGate.Launch(0, 0, 0, 4000, 2000), Is.True);
			Assert.That(RaidLaunchGate.Launch(100, 0, -5, 1000, 500), Is.True, "a negative reading is unknown, never a threat");
			Assert.That(RaidLaunchGate.Covers(0, 0, 1000), Is.True);
		}

		[Test]
		public void BelowTheLaneMarginOrTheArmyShareHolds()
		{
			// Lane margin 1000 permille: the squad must at least equal the remembered lane + target threat.
			Assert.That(RaidLaunchGate.Launch(1000, 1000, 0, 1000, 500), Is.True);
			Assert.That(RaidLaunchGate.Launch(999, 1000, 0, 1000, 500), Is.False);

			// Army share 500 permille: the squad must at least equal half the remembered enemy army.
			Assert.That(RaidLaunchGate.Launch(1000, 0, 2000, 1000, 500), Is.True);
			Assert.That(RaidLaunchGate.Launch(1000, 0, 2001, 1000, 500), Is.False);

			// Both terms must pass.
			Assert.That(RaidLaunchGate.Launch(1500, 1000, 4000, 1000, 500), Is.False, "lane passes, army holds");
			Assert.That(RaidLaunchGate.Launch(1500, 2000, 1000, 1000, 500), Is.False, "army passes, lane holds");

			// RCA G1: 7 guerrillas worth about 1500 against a remembered army of 4700 in the middle hold at the priors.
			Assert.That(RaidLaunchGate.Launch(1500, 4700, 4700, 1000, 500), Is.False);

			// Share 0 = the army term never holds.
			Assert.That(RaidLaunchGate.Launch(1, 0, 1_000_000, 1000, 0), Is.True);
		}

		[Test]
		public void TheThresholdsAndTheCooldownClamp()
		{
			Assert.That(RaidLaunchGate.ClampLaneMargin(0), Is.EqualTo(250));
			Assert.That(RaidLaunchGate.ClampLaneMargin(10000), Is.EqualTo(4000));
			Assert.That(RaidLaunchGate.ClampLaneMargin(1000), Is.EqualTo(1000));
			Assert.That(RaidLaunchGate.ClampArmyShare(-5), Is.EqualTo(0));
			Assert.That(RaidLaunchGate.ClampArmyShare(9999), Is.EqualTo(2000));
			Assert.That(RaidLaunchGate.ClampCooldown(10), Is.EqualTo(150));
			Assert.That(RaidLaunchGate.ClampCooldown(99999), Is.EqualTo(3000));

			// The decision clamps by itself: a margin of 0 still asks for a quarter, one of 100000 asks for no more than four times.
			Assert.That(RaidLaunchGate.Launch(249, 1000, 0, 0, 500), Is.False);
			Assert.That(RaidLaunchGate.Launch(250, 1000, 0, 0, 500), Is.True);
			Assert.That(RaidLaunchGate.Launch(4000, 1000, 0, 100000, 500), Is.True);
			Assert.That(RaidLaunchGate.Launch(1000, 0, 501, 1000, 99999), Is.False, "share clamped to 2000 permille");
			Assert.That(RaidLaunchGate.Launch(1002, 0, 501, 1000, 99999), Is.True);
		}

		[Test]
		public void ThePathThreatIsTheStrongestReadingNotASum()
		{
			var dense = new[] { (0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0), (6, 0) };
			long ThreatAt(int x, int y) => x >= 4 ? 900 : x == 2 ? 300 : 0;

			// Step 4 reads x = 0 and x = 4, then the last cell x = 6: one remembered army read twice counts once.
			Assert.That(RaidLaunchGate.MaxAlong(dense, 4, ThreatAt), Is.EqualTo(900));
			Assert.That(RaidLaunchGate.MaxAlong(dense, 1, (x, y) => x == 2 ? 300 : 0), Is.EqualTo(300));
			Assert.That(RaidLaunchGate.MaxAlong(new[] { (0, 0), (1, 0), (2, 0) }, 4, (x, y) => x == 2 ? 50 : 0), Is.EqualTo(50), "the target end is always read");
			Assert.That(RaidLaunchGate.MaxAlong(Array.Empty<(int X, int Y)>(), 4, (x, y) => 1), Is.EqualTo(0), "no path = unknown");
			Assert.That(RaidLaunchGate.MaxAlong(dense, 0, (x, y) => x), Is.EqualTo(6), "a step below one reads every cell");
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheSixPersonalitiesAndHasItsOwnRestraintRow()
		{
			var info = new SquadManagerBotModuleCAInfo();
			Assert.That(info.RaidLaunchGate, Is.False);
			Assert.That(info.RaidGateLaneMarginPermille, Is.EqualTo(1000));
			Assert.That(info.RaidGateArmySharePermille, Is.EqualTo(500));
			Assert.That(info.RaidGateReformCooldownTicks, Is.EqualTo(750));
			Assert.That(AblationIds.RaidLaunchGate, Is.EqualTo("raid_launch_gate"));

			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tRaidLaunchGate: true$").Count, Is.EqualTo(6), "the six personality squad blocks");

			var switches = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  RL_launch_gate: restraint "));
			Assert.That(switches, Does.Contain("\n  RL_launch_gate:                    #"));
			Assert.That(switches, Does.Contain("    SquadManagerBotModuleCA:\n      RaidLaunchGate: true\n"));

			var learnables = RepoFile("tools/ai/learnables.yaml");
			foreach (var key in new[] { "rl.gate_lane_margin_permille", "rl.gate_army_share_permille", "rl.gate_reform_cooldown_ticks" })
				Assert.That(learnables, Does.Contain("\n    " + key + ":\n"), key);

			Assert.That(Count(learnables, "        switch: RL_launch_gate\n"), Is.EqualTo(3));
			Assert.That(learnables, Does.Contain("        bounds: min=250,max=4000,safety_floor=250,unit=permille\n        prior: 1000\n"));
			Assert.That(learnables, Does.Contain("        bounds: min=0,max=2000,safety_floor=0,unit=permille\n        prior: 500\n"));
			Assert.That(learnables, Does.Contain("        bounds: min=150,max=3000,safety_floor=150,unit=ticks\n        prior: 750\n"));
		}

		[Test]
		public void TheGateSitsBeforeTheGuerrillaLaunchesFromIdleOnly()
		{
			var ground = RepoFile(Bots + "Squads/States/GroundStatesCA.cs");

			// L09 (the frozen/hunt launch and the engage launch): Guerrilla only, before the launch row and the state change.
			Assert.That(Count(ground,
				"if (owner.Type == SquadCAType.Guerrilla && owner.SquadManager.RaidLaunchGateHolds(owner, leader))\n\t\t\t\t\t\treturn;\n\n" +
				"\t\t\t\t\towner.SquadManager.LaunchSourceRecord(owner, \"L09\", owner.Type.ToString(), owner.Units.Count);\n" +
				"\t\t\t\t\towner.FuzzyStateMachine.ChangeState(owner, new GroundUnitsAttackMoveStateCA(), false);"), Is.EqualTo(2));

			// L10 (the aggression launch): Guerrilla only, before the commit.
			Assert.That(ground, Does.Contain(
				"if (owner.Type == SquadCAType.Guerrilla && manager.RaidLaunchGateHolds(owner, leader))\n\t\t\t\t\treturn;\n\n\t\t\t\tmanager.AggressionCommit(owner);"));

			// Nowhere else: the Rush stage launch, the breaker deferral and the in-fight states are not gated.
			Assert.That(Count(ground, "RaidLaunchGateHolds("), Is.EqualTo(3));
			Assert.That(Count(ground, "SquadCAType.Guerrilla && owner.SquadManager.RaidLaunchGateHolds("), Is.EqualTo(2));
			Assert.That(Count(ground, "SquadCAType.Guerrilla && manager.RaidLaunchGateHolds("), Is.EqualTo(1));
		}

		[Test]
		public void SwitchOffReturnsFirstAndTheGateNeverDraws()
		{
			var world = RepoFile(Bots + "SquadManagerBotModuleCA.RaidLaunchGate.cs");
			var pure = RepoFile(Bots + "Squads/RaidLaunchGate.cs");

			Assert.That(world, Does.Contain("internal bool RaidLaunchGateOn => Info.RaidLaunchGate && !ablateRaidLaunchGate.Off(Player, AblationIds.RaidLaunchGate);"));
			Assert.That(world, Does.Contain("if (!RaidLaunchGateOn || owner == null || owner.Type != SquadCAType.Guerrilla || owner.PressureHeld || owner.IsHunting || !owner.IsTargetValid)\n\t\t\t\treturn false;"));
			Assert.That(world, Does.Contain("internal bool RaidLaunchGateCoolingDown => raidGateReformUntilTick > World.WorldTick && RaidLaunchGateOn;"));
			Assert.That(world, Does.Contain("DismissSquad(owner);\n\t\t\treturn true;"), "a held squad goes back to the pool through the existing dismiss path");

			foreach (var text in new[] { world, pure })
			{
				Assert.That(text, Does.Not.Contain("BotRng"), "the gate is deterministic");
				Assert.That(text, Does.Not.Contain("SharedRandom"));
				Assert.That(text, Does.Not.Contain("LocalRandom"));
			}

			// Fog-honest reads only: the merged remembered threat grid and the enemy army estimate seam.
			Assert.That(world, Does.Contain("long RaidGateThreatAt(int x, int y) => TankSneakExposure(new CPos(x, y));"));
			Assert.That(world, Does.Contain("var frame = estimate.Current;"));
			Assert.That(world, Does.Contain("frame.AgeTicks(slot) != int.MaxValue"), "an enemy army never seen is unknown");

			// The learned priors go through the learned-knob seam.
			Assert.That(Count(world, "RefineryLearn.Resolve(raidGateKnobs, key, prior, min, max)"), Is.EqualTo(1));

			// The cooldown stops guerrilla re-forming in the one place squads are opened.
			var manager = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(manager, Does.Contain("SquadCA OpenGuerrillaSquad(IBot bot)\n\t\t{"));
			Assert.That(manager, Does.Contain("if (RaidLaunchGateCoolingDown)\n\t\t\t\treturn null;"));

			// DEV row only under CAMEO_DEV_LOGGING.
			Assert.That(Count(world, "[Conditional(\"CAMEO_DEV_LOGGING\")]"), Is.EqualTo(1));
			Assert.That(world, Does.Contain("PressureLine(\"raid_gate\", decision, null, true)"));
		}
	}
}
