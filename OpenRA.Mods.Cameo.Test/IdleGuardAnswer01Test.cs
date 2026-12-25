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
	// DEFEND-IDLE-ARMY-01 (build 5, 12-bot game): the one home guard was worth enough but stood elsewhere while a building was lost. The far guard's detachment now answers for every own building.
	[TestFixture]
	public sealed class IdleGuardAnswer01Test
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

		// Attack 2,000 against a defence of 1,000 at 150 percent: 1,500 is missing.
		[TestCase(1500, null)]
		[TestCase(1499, FarGuardCA.TooWeak)]
		public void OnlyAWinningDetachmentGoes(int going, string why) =>
			Assert.That(FarGuardCA.PickBlocker(going, DefendArbiterCA.Need(2000, 1000, 150), false, 0, 0, 150), Is.EqualTo(why));

		// The guard sees 1,000 at 150 percent: the rest must be worth 1,500 after the others have left.
		[TestCase(1500, 1000, 150, null)]
		[TestCase(1499, 1000, 150, FarGuardCA.RestTooWeak)]
		[TestCase(5000, 1000, -1, FarGuardCA.RestTooWeak)]
		[TestCase(0, 0, 150, FarGuardCA.RestTooWeak)]
		[TestCase(100, 0, 150, null)]
		public void OutOfAFightTheRestMustStillWin(int rest, int seen, int margin, string why) =>
			Assert.That(FarGuardCA.PickBlocker(1500, 1500, true, rest, seen, margin), Is.EqualTo(why));

		// Yard 1, factory 2, refinery 3: each asks whether ANOTHER building was under a core attack, and when.
		[Test]
		public void ABuildingIsHeldBackOnlyByACoreAttackOnAnotherOne()
		{
			var log = new CoreAttackVictims();
			Assert.That(log.OtherTick(1), Is.EqualTo(-1), "no core attack at all");

			log.Note(1, 100);
			log.Note(1, 120);
			Assert.That(log.OtherTick(1), Is.EqualTo(-1), "its own attack never holds its own answer back");
			Assert.That(log.OtherTick(2), Is.EqualTo(120));

			log.Note(2, 130);
			Assert.That(log.OtherTick(2), Is.EqualTo(120), "the yard still holds the factory back");
			Assert.That(log.OtherTick(1), Is.EqualTo(130));

			log.Note(1, 140);
			log.Note(3, 150);
			Assert.That(log.OtherTick(3), Is.EqualTo(140), "the newest of the others");
			Assert.That(log.OtherTick(2), Is.EqualTo(150));
		}

		[Test]
		public void ADetachmentThatIsTooWeakNeverLeavesAFight() =>
			Assert.That(FarGuardCA.PickBlocker(1000, 1500, true, 9000, 100, 150), Is.EqualTo(FarGuardCA.TooWeak));

		[Test]
		public void AGuardOnItsWayIsOnlySplitForAPlaceWorthMore()
		{
			Assert.That(FarGuardCA.WorthMore(3000, 2000), Is.True);
			Assert.That(FarGuardCA.WorthMore(2000, 2000), Is.False, "a tie keeps the guard on its way");
			Assert.That(FarGuardCA.WorthMore(0, 2000), Is.False);
		}

		[Test]
		public void BothRowsAreOffInCodeArmedInTheSixBlocksAndRegistered()
		{
			var part = RepoFile(Bots + "SquadManagerBotModuleCA.IdleGuardAnswer01.cs");
			Assert.That(part, Does.Contain("public readonly bool DefendIdleArmy = false;"));
			Assert.That(part, Does.Contain("public readonly bool GuardFightSplit = false;"));
			Assert.That(AblationIds.DefendIdleArmy01, Is.EqualTo("defend_idle_army_01"));
			Assert.That(AblationIds.GuardFightSplit01, Is.EqualTo("guard_fight_split_01"));

			var ai = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tFarGuardAnswer: true\n\t\tDefendIdleArmy: true\n\t\tGuardFightSplit: true\n").Count, Is.EqualTo(6));

			var switches = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("  defend_idle_army_01: [far_guard_answer_01]"));
			Assert.That(switches, Does.Contain("  guard_fight_split_01: [defend_idle_army_01]"));
			Assert.That(switches, Does.Contain("  defend_idle_army_01: capability"));
			Assert.That(switches, Does.Contain("  guard_fight_split_01: capability"));
			Assert.That(switches, Does.Contain("      DefendIdleArmy: true\n"));
			Assert.That(switches, Does.Contain("      GuardFightSplit: true\n"));
		}

		[Test]
		public void TheDetachmentPathAsksTheStricterTestsForABuilding()
		{
			var far = RepoFile(Bots + "SquadManagerBotModuleCA.FarGuardAnswer01.cs");
			Assert.That(far, Does.Contain("building ? IdleGuardOtherCore(victim) : CoreUnderAttackNow, farGuardSquad != null"), "only a core attack on another building holds the detachment back");
			Assert.That(far, Does.Contain("FarGuardCA.EndReason(idleGuardBuilding ? IdleGuardOtherCore(farGuardAsset) : CoreUnderAttackNow,"), "and calls one that is out back");
			Assert.That(far, Does.Contain("if (World.WorldTick < idleGuardNextLook)\n\t\t\t\t\treturn;\n\n\t\t\t\tidleGuardNextLook = World.WorldTick + IdleGuardLookTicks;"), "one look per bot and visit");
			Assert.That(far, Does.Contain("(fought == null || !IdleGuardFights(u.Actor, fought))"), "no unit leaves the fight it is in");
			var blocked = far.IndexOf("why = IdleGuardPickBlocker(", StringComparison.Ordinal);
			var moved = far.IndexOf("guard.Units.Remove(unit);", StringComparison.Ordinal);
			Assert.That(blocked, Is.GreaterThan(0).And.LessThan(moved), "the win test comes before any unit moves");

			var pipeline = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(pipeline, Does.Contain("fromPool + fromSquads);\n\t\t\tIdleGuardKeepTask(protectSq, victim);"), "the rest keeps its task");

			var part = RepoFile(Bots + "SquadManagerBotModuleCA.IdleGuardAnswer01.cs");
			Assert.That(part, Does.Contain("if (!GuardFightSplitOn || !AttackNetOn)\n\t\t\t\t\treturn FarGuardCA.GuardFights;"), "without the hit record nobody can tell who fights");
			Assert.That(part, Does.Contain("!victim.Info.HasTraitInfo<LineBuildInfo>()"), "a wall calls nobody");
			Assert.That(part, Does.Contain("guard.ProtectAnchor = idleTaskAnchor;\n\t\t\tguard.ProtectAnchorIsField = idleTaskField;\n\t\t\treleaseScopeGuard = idleTaskGuard;\n"), "no leash and no scope are given back too");
			Assert.That(part, Does.Contain("if (guard.IsTargetVisible)\n\t\t\t\treturn guard.Target.CenterPosition;\n\n\t\t\treturn idleSeenTarget == guard.TargetActor.ActorID ? idleSeenPos : null;"), "a hidden target counts where it was last seen");
			Assert.That(Regex.Matches(part, @"guard\.Target\.CenterPosition").Count, Is.EqualTo(3), "the live place is read only for a seen target");

			var core = RepoFile(Bots + "SquadManagerBotModuleCA.GuardFloor.cs");
			Assert.That(core, Does.Contain("coreAttackTick = World.WorldTick;\n\t\t\telse\n\t\t\t\treturn;\n"), "only a core attack is recorded with its building");
		}
	}
}
