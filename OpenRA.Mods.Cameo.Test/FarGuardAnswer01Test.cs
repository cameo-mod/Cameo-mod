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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-HIT-FAR-GUARD-01 part B (build 4 case 1: the pool was empty and the guard stood about 80 cells from the hit harvester): a far guard sends the missing part.
	[TestFixture]
	public sealed class FarGuardAnswer01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		[Test]
		public void AnEmptyPoolWithAFarGuardSendsTheNeededPartNearestFirst()
		{
			var missing = DefendArbiterCA.Need(1000, 0, 100);
			Assert.That(FarGuardCA.Blocker(true, missing, false, false, false, true), Is.Null);

			// Three guard units of 600: the two nearest cover 1000, the third stays with the guard.
			var pick = DefendArbiterCA.PickNearest(new[]
			{
				new DefendCandidate(0, 600, 900),
				new DefendCandidate(1, 600, 100),
				new DefendCandidate(2, 600, 400),
			}, missing);
			Assert.That(pick, Is.EqualTo(new[] { 1, 2 }));
		}

		[Test]
		public void NobodyIsSentWhileTheCoreIsUnderAttack() =>
			Assert.That(FarGuardCA.Blocker(true, 1000, true, false, false, true), Is.EqualTo(FarGuardCA.CoreAttack));

		[TestCase(false, 1000, false, false, true, FarGuardCA.AttackerUnseen)]
		[TestCase(true, 0, false, false, true, FarGuardCA.Covered)]
		[TestCase(true, -200, false, false, true, FarGuardCA.Covered)]
		[TestCase(true, 1000, true, false, true, FarGuardCA.DetachmentOut)]
		[TestCase(true, 1000, false, true, true, FarGuardCA.GuardBusy)]
		[TestCase(true, 1000, false, false, false, FarGuardCA.GuardNear)]
		public void EveryOtherRefusalNamesItsReason(bool seen, int missing, bool detachmentOut, bool otherAsset, bool far, string why) =>
			Assert.That(FarGuardCA.Blocker(seen, missing, false, detachmentOut, otherAsset, far), Is.EqualTo(why));

		[Test]
		public void TheTravelTimeAndTheExits()
		{
			Assert.That(FarGuardCA.ArrivalTicks(80 * 1024, 100), Is.EqualTo(819));
			Assert.That(FarGuardCA.ArrivalTicks(1024, 0), Is.EqualTo(int.MaxValue), "a unit that cannot move never arrives");

			Assert.That(FarGuardCA.EndReason(true, 100, 100, 250, 1600), Is.EqualTo(FarGuardCA.CoreAttack));
			Assert.That(FarGuardCA.EndReason(false, 1600, 1599, 250, 1600), Is.EqualTo(FarGuardCA.Deadline));
			Assert.That(FarGuardCA.EndReason(false, 350, 100, 250, 1600), Is.EqualTo(FarGuardCA.Quiet));
			Assert.That(FarGuardCA.EndReason(false, 349, 100, 250, 1600), Is.Null);
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheSixBlocksAndRegistered()
		{
			var part = RepoFile(Bots + "SquadManagerBotModuleCA.FarGuardAnswer01.cs");
			Assert.That(part, Does.Contain("public readonly bool FarGuardAnswer = false;"));
			Assert.That(part, Does.Contain("public const string FarGuardAnswer01 = \"far_guard_answer_01\";"));
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"\n\t\tFarGuardAnswer: true\n").Count, Is.EqualTo(6));

			var switches = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("  far_guard_answer_01: []"));
			Assert.That(switches, Does.Contain("  far_guard_answer_01: capability"));
			Assert.That(switches, Does.Contain("      FarGuardAnswer: true\n"));
		}

		[Test]
		public void TheArbiterCallsItAfterItsOwnPicksAndTheDetachmentIsNotTheGuard()
		{
			var pipeline = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(pipeline, Does.Contain("var farGuardBefore = FarGuardAnswerOn ? protectSq.Units.ToHashSet() : null;"), "off = nothing read, nobody sent");
			Assert.That(pipeline, Does.Contain("FarGuardSend(protectSq, attacker, victim, farGuardBefore, FarGuardMissing(victim, attack, defence, margin, need, got), fromPool + fromSquads);"));

			var main = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(main, Does.Contain("FarGuardNoteTask(protectSq, victim);\n\t\t\tNoteGuardReleaseHit(protectSq, victim, replace: true);"), "the task is read before this hit can rebind it");
			Assert.That(main, Does.Contain("PrepositionDefenceTick(bot);\n\t\t\tFarGuardTick();"));
			Assert.That(main, Does.Contain("return Squads.FirstOrDefault(s => s.Type == type && !ReferenceEquals(s, farGuardSquad));"));
			Assert.That(main, Does.Contain("if (ReferenceEquals(s, farGuardSquad))\n\t\t\t\t\t\t\tcontinue;"), "no squad states for the detachment");

			var part = RepoFile(Bots + "SquadManagerBotModuleCA.FarGuardAnswer01.cs");
			Assert.That(part, Does.Contain("!(victim.Info.HasTraitInfo<HarvesterInfo>() || victim.Info.HasTraitInfo<RefineryInfo>())"), "harvester and refinery from trait info, no type list");
			Assert.That(part, Does.Contain("attacker.CanBeViewedByPlayer(Player)"), "only a seen attacker");
			Assert.That(part, Does.Contain("DefendArbiterCA.PickNearest("));
		}
	}
}
