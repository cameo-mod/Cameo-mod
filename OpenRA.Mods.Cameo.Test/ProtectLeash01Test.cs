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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class ProtectLeash01Test
	{
		// PROTECT-LEASH-01, the pure half (ProtectLeashCA). Every number here is a test input; the production values are learned knobs with priors and safety clamps.

		static readonly int[] Xs = { 10, 20, 14 };
		static readonly int[] Ys = { 10, 10, 18 };

		[Test]
		public void CoreIsTheSpreadOfTheHomeCluster()
		{
			// Mean cell (14, 12); the farthest member is (20, 10): dx 6, dy -2 -> 40 -> 6 cells; (14,18): dy 6 -> 36 -> 6; (10,10): dx -4, dy -2 -> 20.
			Assert.That(ProtectLeashCA.CoreCells(Xs, Ys), Is.EqualTo(6));
			Assert.That(ProtectLeashCA.CoreCells(new[] { 5 }, new[] { 5 }), Is.EqualTo(0), "one building: no spread");
			Assert.That(ProtectLeashCA.CoreCells(Array.Empty<int>(), Array.Empty<int>()), Is.EqualTo(0), "no cluster: no core");
		}

		[Test]
		public void HomeDistanceIsTheNearestMemberAndFollowsTheCrawl()
		{
			Assert.That(ProtectLeashCA.NearestCells(20, 14, Xs, Ys), Is.EqualTo(4), "nearest is (20,10)");
			Assert.That(ProtectLeashCA.NearestCells(0, 0, Array.Empty<int>(), Array.Empty<int>()), Is.EqualTo(-1), "no home");

			// The crawl adds a forward building: the cell far from the old base is now near a home building.
			var xs = new[] { 10, 20, 14, 60 };
			var ys = new[] { 10, 10, 18, 40 };
			Assert.That(ProtectLeashCA.NearestCells(58, 40, xs, ys), Is.EqualTo(2));
			Assert.That(ProtectLeashCA.NearestCells(58, 40, Xs, Ys), Is.GreaterThan(30));
		}

		[Test]
		public void NearestIndexAndDistanceAreIntegerAndTotal()
		{
			Assert.That(ProtectLeashCA.NearestIndex(20, 14, Xs, Ys), Is.EqualTo(1), "(20,10) is nearest");
			Assert.That(ProtectLeashCA.NearestIndex(0, 0, Array.Empty<int>(), Array.Empty<int>()), Is.EqualTo(-1));
			Assert.That(ProtectLeashCA.NearestIndex(15, 10, new[] { 10, 20 }, new[] { 10, 10 }), Is.EqualTo(0), "a tie takes the first");
			Assert.That(ProtectLeashCA.DistanceCells(0, 0, 3, 4), Is.EqualTo(5));
			Assert.That(ProtectLeashCA.DistanceCells(3, 4, 0, 0), Is.EqualTo(5));
			Assert.That(ProtectLeashCA.DistanceCells(7, 7, 7, 7), Is.EqualTo(0));
			Assert.That(ProtectLeashCA.DistanceCells(0, 0, 1, 1), Is.EqualTo(1), "floor of 1.41");
		}

		[Test]
		public void LeashIsAPermilleOfTheCoreWithinSafetyClamps()
		{
			Assert.That(ProtectLeashCA.LeashCells(10, 1800, 200), Is.EqualTo(18));
			Assert.That(ProtectLeashCA.LeashCells(10, 0, 200), Is.EqualTo(11), "permille clamps to 1000 and the leash never sits inside the core (core + 1)");
			Assert.That(ProtectLeashCA.LeashCells(10, 99999, 200), Is.EqualTo(40), "permille clamps to 4000");
			Assert.That(ProtectLeashCA.LeashCells(100, 4000, 150), Is.EqualTo(150), "never beyond the map");
			Assert.That(ProtectLeashCA.LeashCells(0, 1800, 200), Is.EqualTo(1), "a one-building base: 1 cell");
			Assert.That(ProtectLeashCA.LeashCells(-5, 1800, 200), Is.EqualTo(1));
			Assert.That(ProtectLeashCA.LeashCells(10, 1800, 3), Is.EqualTo(11), "a map clamp below the core cannot put the leash inside it");
		}

		[Test]
		public void BeyondLeashAndInsideCoreHandleAnUnknownHome()
		{
			Assert.That(ProtectLeashCA.BeyondLeash(18, 18), Is.False);
			Assert.That(ProtectLeashCA.BeyondLeash(19, 18), Is.True);
			Assert.That(ProtectLeashCA.BeyondLeash(-1, 18), Is.False, "no home, no leash");
			Assert.That(ProtectLeashCA.InsideCore(10, 10), Is.True);
			Assert.That(ProtectLeashCA.InsideCore(11, 10), Is.False);
			Assert.That(ProtectLeashCA.InsideCore(-1, 10), Is.True, "an unknown home counts as the core: fight");
		}

		[Test]
		public void LeaderFarWithATargetInsideTheLeashIsNotBeyondAndDoesNotWalkBack()
		{
			// Fable F1 (71f42373): a squad drafted at home for a far field (or at the far end of a long crawl base) goes to the fight.
			Assert.That(ProtectLeashCA.LeashInput(leaderBeyond: true, hasTarget: true, targetBeyond: false), Is.False, "leader far, target inside the leash = not beyond");
			Assert.That(ProtectLeashCA.LeashWalkBack(leaderBeyond: true, hasTarget: true, targetBeyond: false), Is.False, "leader far, target inside the leash = no walk-back");

			Assert.That(ProtectLeashCA.LeashInput(true, false, false), Is.True, "leader far, no target = beyond");
			Assert.That(ProtectLeashCA.LeashWalkBack(true, false, false), Is.True, "leader far, no target = walk back");
			Assert.That(ProtectLeashCA.LeashInput(true, true, true), Is.True, "leader far, target beyond = beyond");
			Assert.That(ProtectLeashCA.LeashWalkBack(true, true, true), Is.True, "leader far, target beyond = walk back");
			Assert.That(ProtectLeashCA.LeashInput(false, true, true), Is.True, "target beyond = beyond (the target is dropped)");
			Assert.That(ProtectLeashCA.LeashWalkBack(false, true, true), Is.False, "leader inside = no walk-back");
			Assert.That(ProtectLeashCA.LeashInput(false, true, false), Is.False);
			Assert.That(ProtectLeashCA.LeashInput(false, false, false), Is.False);
			Assert.That(ProtectLeashCA.LeashWalkBack(false, false, false), Is.False);
		}

		[Test]
		public void VerdictAlwaysFightsInsideTheCore()
		{
			Assert.That(ProtectLeashCA.Judge(5, 10, 100, 1, 1000000, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Core), "one weak unit, huge enemy, still the core");
			Assert.That(ProtectLeashCA.Judge(-1, 10, 0, 0, 1000000, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Core));
		}

		[Test]
		public void VerdictOutsideTheCoreNeedsUnitsAndCover()
		{
			// Outside the core: fewer units than the minimum commit refuses, whatever the value.
			Assert.That(ProtectLeashCA.Judge(15, 10, 9000, 2, 100, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseSmall));
			Assert.That(ProtectLeashCA.Judge(15, 10, 9000, 3, 100, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));

			// Cover at the margin: own x 1000 >= enemy x milli. Enemy 5000 at 1200 milli needs own 6000.
			Assert.That(ProtectLeashCA.Judge(15, 10, 6000, 5, 5000, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));
			Assert.That(ProtectLeashCA.Judge(15, 10, 5999, 5, 5000, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseWeak));

			// Nothing known or seen that can fight: engage (a lone truck is not a threat).
			Assert.That(ProtectLeashCA.Judge(15, 10, 100, 3, 0, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));
		}

		[Test]
		public void VerdictKnobsAreClampedAndProductsSaturate()
		{
			// engageMilli below its clamp (800) behaves as 800: enemy 5000 needs own 4000.
			Assert.That(ProtectLeashCA.Judge(15, 10, 4000, 5, 5000, 1, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));
			Assert.That(ProtectLeashCA.Judge(15, 10, 3999, 5, 5000, 1, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseWeak));

			// minCommit above its clamp (8) behaves as 8.
			Assert.That(ProtectLeashCA.Judge(15, 10, 9000, 7, 100, 1200, 99), Is.EqualTo(ProtectLeashCA.Verdict.RefuseSmall));

			// No wrap on huge inputs.
			Assert.That(ProtectLeashCA.Judge(15, 10, long.MaxValue, 5, long.MaxValue, 4000, 3), Is.EqualTo(ProtectLeashCA.Verdict.Engage));
			Assert.That(ProtectLeashCA.Judge(15, 10, 1, 5, long.MaxValue, 4000, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseWeak));
			Assert.That(ProtectLeashCA.Judge(15, 10, -5, 5, 10, 1200, 3), Is.EqualTo(ProtectLeashCA.Verdict.RefuseWeak), "negative own value reads as 0");
		}

		[Test]
		public void KeepCountCoversTheKnownThreatThenReleasesTheRest()
		{
			var values = new long[] { 3000, 2000, 1000, 500, 500 };

			// Threat 2000 at 1500 milli needs 3000: the first unit covers it, the floor (3) keeps three.
			Assert.That(ProtectLeashCA.KeepCount(values, 2000, 1500, 3), Is.EqualTo(3));

			// Threat 6000 at 1500 milli needs 9000: nothing covers it, keep all five.
			Assert.That(ProtectLeashCA.KeepCount(values, 6000, 1500, 3), Is.EqualTo(5));

			// Threat 4000 needs 6000: 3000 + 2000 + 1000 = 6000 at the third unit.
			Assert.That(ProtectLeashCA.KeepCount(values, 4000, 1500, 1), Is.EqualTo(3));

			// No known threat: only the minimum commit stays.
			Assert.That(ProtectLeashCA.KeepCount(values, 0, 1500, 2), Is.EqualTo(2));

			// A squad smaller than the floor keeps what it has; an empty squad keeps 0.
			Assert.That(ProtectLeashCA.KeepCount(new long[] { 700 }, 0, 1500, 3), Is.EqualTo(1));
			Assert.That(ProtectLeashCA.KeepCount(Array.Empty<long>(), 5000, 1500, 3), Is.EqualTo(0));

			// keepMilli below its clamp (1000) behaves as 1000: threat 3000 needs exactly 3000.
			Assert.That(ProtectLeashCA.KeepCount(values, 3000, 1, 1), Is.EqualTo(1));
		}

		[Test]
		public void PriorsAreInsideTheirClamps()
		{
			Assert.That(ProtectLeashCA.LeashPrior, Is.InRange(ProtectLeashCA.MinLeash, ProtectLeashCA.MaxLeash));
			Assert.That(ProtectLeashCA.EngagePrior, Is.InRange(ProtectLeashCA.MinEngage, ProtectLeashCA.MaxEngage));
			Assert.That(ProtectLeashCA.CommitPrior, Is.InRange(ProtectLeashCA.MinCommit, ProtectLeashCA.MaxCommit));
			Assert.That(ProtectLeashCA.KeepPrior, Is.InRange(ProtectLeashCA.MinKeep, ProtectLeashCA.MaxKeep));
		}
	}

	/// <summary>
	/// PROTECT-LEASH-01 slice 1 (row protect_leash), the wiring half: source-shape pins in the Squad02 pattern. The live behaviour is checked by the alone compile and the playtest.
	/// </summary>
	[TestFixture]
	public class ProtectLeash01SourceTest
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

		static string Between(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), "missing: " + from);
			var b = text.IndexOf(to, a, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), "missing after it: " + to);
			return text.Substring(a, b - a);
		}

		[Test]
		public void LeashGuardRunsBeforeTheQuietBranchAndOnlyWhenTheRowApplies()
		{
			var states = RepoFile(Bots + "Squads/States/ProtectionStatesCA.cs");
			var guard = states.IndexOf("if (owner.SquadManager.ProtectLeashApplies(owner) && LeashGuard(owner, leader, ref closestEnemy))\n\t\t\t\treturn;", StringComparison.Ordinal);
			var quiet = states.IndexOf("if (closestEnemy == null && (!owner.IsTargetValid || !owner.IsTargetVisible))", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThan(0), "the guard call is gated by ProtectLeashApplies");
			Assert.That(quiet, Is.GreaterThan(guard), "a target dropped by the leash must reach the quiet branch below the guard");
		}

		[Test]
		public void LeashGuardAddsNoDirectOrderSiteAndDropsTargetsBeyondTheLeash()
		{
			var states = RepoFile(Bots + "Squads/States/ProtectionStatesCA.cs");
			var body = Between(states, "bool LeashGuard(", "// AR-S: the latch wins");
			Assert.That(body, Does.Not.Contain("QueueOrder("), "the return walk goes through QueueDeduped like every other squad order");
			Assert.That(body, Does.Contain("QueueDeduped(owner, \"Move\""));
			Assert.That(body, Does.Contain("closestEnemy = null;"));
			Assert.That(body, Does.Contain("owner.TargetActor = null;"));
			Assert.That(body, Does.Contain("leashEpisode.Eval(beyond, sm.Info.ProtectionLureEnterConfirmTicks, sm.Info.ProtectionLureAbortConfirmTicks)"));

			// Fable F1: the latch input and the walk-back go through the pure helpers, so a far leader with a target inside the leash goes to the fight.
			Assert.That(body, Does.Contain("var beyond = ProtectLeashCA.LeashInput(leaderBeyond, hasTarget, targetBeyond);"));
			Assert.That(body, Does.Contain("if (!ProtectLeashCA.LeashWalkBack(leaderBeyond, hasTarget, targetBeyond))\n\t\t\t\treturn false;"));
			Assert.That(body, Does.Not.Contain("if (!leaderBeyond)"));
		}

		[Test]
		public void LeashAppliesOnlyToAnOwnBaseRaiseThatIsNotServingAnAlly()
		{
			var world = RepoFile(Bots + "SquadManagerBotModuleCA.ProtectLeash.cs");
			Assert.That(world, Does.Contain("squad.ProtectAnchor.HasValue && allyDefendOpen == null && allyAssistOpen == null && ProtectLeashOn;"));
			Assert.That(world, Does.Contain("Info.ProtectLeashEnabled && !IsTraitDisabled && !ablateProtectLeash.Off(Player, AblationIds.ProtectLeash)"));
		}

		[Test]
		public void TheAnchorIsSetOnlyByProtectOwnAndClearedWithTheSquad()
		{
			var main = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			var protectOwn = Between(main, "void ProtectOwn(Actor attacker)", "if (DefendArbiterOn)");
			Assert.That(protectOwn, Does.Contain("if (ProtectLeashOn)\n\t\t\t\tprotectSq.ProtectAnchor = ProtectAnchorCell(victim, attacker);"));
			Assert.That(main, Does.Contain("protectSq.Units.Clear();\n\t\t\tprotectSq.ProtectAnchor = null;\n"));

			// One writer of the anchor outside the release: ProtectOwn. Every other raiser leaves it as it is.
			Assert.That(System.Text.RegularExpressions.Regex.Matches(main, @"ProtectAnchor = ProtectAnchorCell\(").Count, Is.EqualTo(1));
		}

		[Test]
		public void AThreatenedOwnFieldCountsAsCoreAndLivesWithTheAnchor()
		{
			var main = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			var protectOwn = Between(main, "void ProtectOwn(Actor attacker)", "if (DefendArbiterOn)");
			Assert.That(protectOwn, Does.Contain("protectSq.ProtectAnchorIsField = ProtectLeashOn && ProtectAnchorIsFieldRaise(victim);"));
			Assert.That(main, Does.Contain("protectSq.ProtectAnchor = null;\n\t\t\tprotectSq.ProtectAnchorIsField = false;\n"), "the field flag is cleared with the anchor");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(main, @"ProtectAnchorIsField = ").Count, Is.EqualTo(2), "one writer in ProtectOwn, one clear in the release");

			var world = RepoFile(Bots + "SquadManagerBotModuleCA.ProtectLeash.cs");
			Assert.That(world, Does.Contain("victim != null && victim.Info.HasTraitInfo<HarvesterInfo>()"), "a field raise is a harvester raise, from trait info, no type list");

			// The cap: within the field's leash the home cap holds, so only the anchor leash binds a field raise.
			var beyond = Between(world, "internal bool ProtectBeyond(", "internal CPos ProtectReturnCell(");
			Assert.That(beyond, Does.Contain("if (squad.ProtectAnchorIsField)\n\t\t\t\t\treturn false;"));
			Assert.That(beyond.IndexOf("squad.ProtectAnchorIsField", StringComparison.Ordinal), Is.GreaterThan(beyond.IndexOf("BeyondLeash(ProtectLeashCA.DistanceCells(", StringComparison.Ordinal)),
				"the anchor leash is checked before the field skips the home cap");

			var back = Between(world, "internal CPos ProtectReturnCell(", "internal void ProtectDiag(");
			Assert.That(back, Does.Contain("squad.ProtectAnchorIsField && squad.ProtectAnchor is { } field"));
			Assert.That(back, Does.Contain("return field;"));
		}

		[Test]
		public void TheRowIsOffByDefaultAndArmedInEveryGenericBlock()
		{
			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.ProtectLeash.cs");
			Assert.That(info, Does.Contain("public readonly bool ProtectLeashEnabled = false;"));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, @"(?m)^\t\tProtectLeashEnabled: true$").Count, Is.EqualTo(6));
		}

		[Test]
		public void TheLeashFloorIsTheSquadsOwnScanRadiusAndNoCoreRadiusIsFixed()
		{
			var world = RepoFile(Bots + "SquadManagerBotModuleCA.ProtectLeash.cs");
			Assert.That(world, Does.Contain("Math.Max(protectHomeCore, Info.ProtectionScanRadius)"));
			Assert.That(world, Does.Contain("TeamLeadRaiderKnob(ProtectLeashCA.LeashKnob, ProtectLeashCA.LeashPrior, ProtectLeashCA.MinLeash, ProtectLeashCA.MaxLeash)"));
		}
	}
}
