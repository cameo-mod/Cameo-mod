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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// INFANTRY-RUSH-01 (USER playtest 12-07: "no infantry rush"): the pure rules of the early infantry raid (InfantryRush), the switch and row, and the pins of the three hooks.
	/// </summary>
	[TestFixture]
	public class InfantryRush01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheSquadFormsFromTheLeadBeforeTheOnsetUntilTheWindowCloses()
		{
			Assert.That(InfantryRush.Forming(599, 1500, 900, 3000), Is.False, "before the lead");
			Assert.That(InfantryRush.Forming(600, 1500, 900, 3000), Is.True, "the lead starts at onset - 900");
			Assert.That(InfantryRush.Forming(4499, 1500, 900, 3000), Is.True);
			Assert.That(InfantryRush.Forming(4500, 1500, 900, 3000), Is.False, "the window is over");
			Assert.That(InfantryRush.Expired(4499, 1500, 3000), Is.False);
			Assert.That(InfantryRush.Expired(4500, 1500, 3000), Is.True);
		}

		[Test]
		public void ItLaunchesOnlyWithTheOnsetAndThePackage()
		{
			Assert.That(InfantryRush.Ready(1499, 1500, 4, 4), Is.False, "too early");
			Assert.That(InfantryRush.Ready(1500, 1500, 3, 4), Is.False, "package not met");
			Assert.That(InfantryRush.Ready(1500, 1500, 4, 4), Is.True);
		}

		[Test]
		public void ThePackageIsTheValueOverThePriceWithinThreeToEight()
		{
			Assert.That(InfantryRush.PackageUnits(1000, 100, 3, 8), Is.EqualTo(8), "10 units clamp to 8");
			Assert.That(InfantryRush.PackageUnits(1000, 250, 3, 8), Is.EqualTo(4));
			Assert.That(InfantryRush.PackageUnits(1000, 300, 3, 8), Is.EqualTo(4), "rounds up: 3.33 -> 4");
			Assert.That(InfantryRush.PackageUnits(600, 1000, 3, 8), Is.EqualTo(3), "never below 3");
			Assert.That(InfantryRush.PackageUnits(1000, 0, 3, 8), Is.EqualTo(3), "unknown price = the minimum");
		}

		[Test]
		public void TheDemandIsPostedBeforeAdmissionAndOnlyExistingUnitsArePresent()
		{
			Assert.That(InfantryRush.Demand(0, 4, 0), Is.EqualTo(4), "nothing exists yet: the full ask, posted before any admission");
			Assert.That(InfantryRush.Demand(1, 4, 0), Is.EqualTo(3));
			Assert.That(InfantryRush.Demand(1, 4, 2), Is.EqualTo(1), "requested or in production only reduce the ask");
			Assert.That(InfantryRush.Demand(4, 4, 0), Is.EqualTo(0));
			Assert.That(InfantryRush.Demand(0, 4, 9), Is.EqualTo(0), "never negative");
		}

		[Test]
		public void AUnitIsAdmittedOnlyWhileTheSquadFormsAndIsBelowItsPackage()
		{
			Assert.That(InfantryRush.Admits(1000, 1500, 900, 3000, 3, 4), Is.True);
			Assert.That(InfantryRush.Admits(1000, 1500, 900, 3000, 4, 4), Is.False, "package full");
			Assert.That(InfantryRush.Admits(100, 1500, 900, 3000, 0, 4), Is.False, "before the lead");
			Assert.That(InfantryRush.Admits(5000, 1500, 900, 3000, 0, 4), Is.False, "after the window");
		}

		[Test]
		public void TheTargetIsTheNearestUnexploredStartAndNeverAnExploredOne()
		{
			var starts = new[] { new CPos(10, 10), new CPos(60, 60), new CPos(90, 20) };
			var from = new CPos(0, 0);
			long Dist(CPos c) => (long)(c.X - from.X) * (c.X - from.X) + (long)(c.Y - from.Y) * (c.Y - from.Y);
			Assert.That(InfantryRush.NearestUnexplored(starts, Dist, c => false), Is.EqualTo(new CPos(10, 10)));
			Assert.That(InfantryRush.NearestUnexplored(starts, Dist, c => c.X == 10), Is.EqualTo(new CPos(60, 60)), "an explored start is skipped (seen empty)");
			Assert.That(InfantryRush.NearestUnexplored(starts, Dist, c => true), Is.Null, "none left");
			var tested = 0;
			Assert.That(InfantryRush.NearestUnexplored(starts, Dist, c => { tested++; return false; }), Is.EqualTo(new CPos(10, 10)));
			Assert.That(tested, Is.EqualTo(1), "nearest first: the costly skip test runs for one start only");
		}

		[Test]
		public void TheTargetReadsOnlyPublicStartsMinusOwnAndAlliedHomesAndTheShroud()
		{
			var src = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.InfantryRush.cs");
			Assert.That(src, Does.Contain("d.Value.Value == \"mpspawn\""));
			Assert.That(src, Does.Contain("p == Player || BotTeam.SameTeam(Player, p)"), "only own and allied homes are removed; a non-allied home is never read");
			Assert.That(src, Does.Contain("Player.Shroud.IsExplored(c)"));
			Assert.That(src, Does.Match(@"if \(infantryRushStarts != null\)\s+return infantryRushStarts;"), "the public starts are read once");
			Assert.That(src.Split('\n').Count(l => l.Contains("ActorDefinitions")), Is.EqualTo(1), "one scan of the map actors");
			Assert.That(src, Does.Contain("infantryRushRetryTick = now + InfantryRushRetryTicks;"), "no rescan right after exhaustion");
			Assert.That(src, Does.Contain("infantryRushRejected[key] = now;"), "its own rejection table, not the stalemate scout's");
			Assert.That(src, Does.Not.Contain("scoutRejected[c]"));
			Assert.That(src, Does.Contain("infantryRushReachable[key] = now;"), "a reachable start is memoized");
			var squad = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			// AIR-SCOUT-01 reads the same public starts, so the load-time build also runs for AirScoutOn (the switch order is the only change).
			Assert.That(squad, Does.Match(@"if \(Info\.InfantryRush \|\| Info\.AirScoutOn\)\s+InfantryRushStarts\(\);"), "the starts are built at load");
			Assert.That(src, Does.Contain("StalemateScoutCell(leader, mobile)"), "after the public starts, the scout module's stale region (combined raid and scout)");
			Assert.That(src, Does.Contain("PathExistsForLocomotor"), "an unreachable start is skipped");
			Assert.That(src, Does.Not.Contain("FrozenActorLayer"), "the remembered-enemy tiers are the ordinary pick");
		}

		[Test]
		public void TheDestinationIssuedIsTheCellThatWasPathChecked()
		{
			// CHATGPT S6 P1: the reachability check validates the nearest legal cell to a public start; the squad must be sent to that cell, not to the raw start.
			var src = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.InfantryRush.cs");
			Assert.That(src, Does.Contain("infantryRushDestination[key] = cell;"), "the validated cell is recorded with the memoized reachability");
			Assert.That(src, Does.Contain("infantryRushDestination.TryGetValue(startKey, out var validated)"), "the target is the validated cell");
			Assert.That(src, Does.Not.Contain("CPos? target = start;"), "the raw start is no longer the issued destination");
			Assert.That(src, Does.Not.Contain(": start;"), "no raw-start fallback (N2: fail closed)");
			Assert.That(src, Does.Contain("infantryRushReachable.Remove(startKey);"), "a missing destination drops the reachable entry");
			Assert.That(src, Does.Match(@"infantryRushReachable\.Remove\(startKey\);\s+return false;"), "and issues nothing");
		}

		[Test]
		public void TheReachabilityMemosAreKeyedByStartAndLocomotor()
		{
			// Workhorse N1: the rush members can differ and the leader changes, so a start verified for one locomotor says nothing about another.
			var src = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.InfantryRush.cs");
			Assert.That(src, Does.Contain("Dictionary<(CPos Start, string Locomotor), int> infantryRushRejected"));
			Assert.That(src, Does.Contain("Dictionary<(CPos Start, string Locomotor), int> infantryRushReachable"));
			Assert.That(src, Does.Contain("Dictionary<(CPos Start, string Locomotor), CPos> infantryRushDestination"));
			Assert.That(src, Does.Contain("var locomotor = mobile.Locomotor.Info.Name;"));
			Assert.That(src, Does.Contain("var key = (c, locomotor);"));
			Assert.That(src, Does.Not.Contain("infantryRushReachable[c]").And.Not.Contain("infantryRushRejected[c]").And.Not.Contain("infantryRushDestination[c]"), "no memo is keyed by the start alone");
		}

		[Test]
		public void TheReadyAndExpiredBoundariesAreExactAndReadyWinsATie()
		{
			// Workhorse N4: one tick either side of every edge. Onset 1500, window 3000 (expires at 4500), package 4.
			Assert.That(InfantryRush.Ready(1499, 1500, 9, 4), Is.False, "a full squad one tick before the onset is not ready");
			Assert.That(InfantryRush.Ready(1500, 1500, 3, 4), Is.False, "one short of the package");
			Assert.That(InfantryRush.Ready(1500, 1500, 4, 4), Is.True, "exactly the package at exactly the onset");
			Assert.That(InfantryRush.Ready(1501, 1500, 5, 4), Is.True, "over the package");
			Assert.That(InfantryRush.Ready(1500, 1500, 1, 0), Is.True, "a zero package still needs one unit");
			Assert.That(InfantryRush.Ready(1500, 1500, 0, 0), Is.False, "and never an empty squad");
			Assert.That(InfantryRush.Expired(4499, 1500, 3000), Is.False);
			Assert.That(InfantryRush.Expired(4500, 1500, 3000), Is.True);
			Assert.That(InfantryRush.Forming(1500 - 300 - 1, 1500, 300, 3000), Is.False, "one tick before the lead");
			Assert.That(InfantryRush.Forming(1500 - 300, 1500, 300, 3000), Is.True, "the lead edge is inclusive");
			Assert.That(InfantryRush.Forming(4499, 1500, 300, 3000), Is.True);
			Assert.That(InfantryRush.Forming(4500, 1500, 300, 3000), Is.False, "the window edge is exclusive, the same tick as Expired");
			// At the expiry tick a complete package is Ready AND Expired: InfantryRushHolds checks Ready first, so the package launches instead of being dismissed.
			Assert.That(InfantryRush.Ready(4500, 1500, 4, 4) && InfantryRush.Expired(4500, 1500, 3000), Is.True);
			var src = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.InfantryRush.cs");
			Assert.That(src.IndexOf("InfantryRush.Ready(now, onset, present", StringComparison.Ordinal), Is.GreaterThan(0));
			Assert.That(src.IndexOf("InfantryRush.Ready(now, onset, present", StringComparison.Ordinal), Is.LessThan(src.IndexOf("InfantryRush.Expired(now, onset", StringComparison.Ordinal)), "Ready is checked before Expired");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedForEverySquadManagerAndTheRowAndKnobsExist()
		{
			var info = new SquadManagerBotModuleCAInfo();
			Assert.That(info.InfantryRush, Is.False);
			Assert.That(info.InfantryRushOnsetTick, Is.EqualTo(1500));
			Assert.That(info.InfantryRushPackageValue, Is.EqualTo(1000));
			Assert.That(AblationIds.InfantryRush, Is.EqualTo("ir_infantry_rush"));
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var armed = yaml.Split('\n').Count(l => l.Trim() == "InfantryRush: true");
			var harv = yaml.Split('\n').Count(l => l.Trim() == "RaidHarvEnabled: true");
			Assert.That(armed, Is.EqualTo(harv), "armed in every personality block that has the raid module");
			var reg = RepoFile("tools/ai/learnables.yaml");
			Assert.That(reg, Does.Contain("    ir.onset_tick:\n"));
			Assert.That(reg, Does.Contain("    ir.package_value:\n"));
			var src = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.InfantryRush.cs");
			Assert.That(src, Does.Contain("\"ir.onset_tick\"").And.Contain("\"ir.package_value\""));
			Assert.That(src, Does.Contain("internal bool InfantryRushOn => Info.InfantryRush && !ablateInfantryRush.Off(Player, AblationIds.InfantryRush);"));
		}

		[Test]
		public void TheThreeHooksAreWired()
		{
			var squad = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(squad, Does.Contain("InfantryRushDemand(bot);"));
			Assert.That(squad, Does.Contain("else if (InfantryRushAdmit(bot, a) is { } rushSquad)"));
			var cap = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.HarassCap.cs");
			Assert.That(cap, Does.Contain("if (IsInfantryRushSquad(s))\n\t\t\t\treturn false;"));
			var states = RepoFile("OpenRA.Mods.CA/Traits/BotModules/Squads/States/GroundStatesCA.cs");
			Assert.That(states, Does.Contain("if (owner.SquadManager.InfantryRushHolds(owner))\n\t\t\t\treturn false;"));
			Assert.That(states, Does.Contain("PickSquadTarget(owner, tryHighValue, riskCheck) || owner.SquadManager.InfantryRushTarget(owner)"));
		}
	}
}
