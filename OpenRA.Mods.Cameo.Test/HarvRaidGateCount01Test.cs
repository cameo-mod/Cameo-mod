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
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RAID-GATE-COUNT-01: source pins of the DEV counters of the harvester raid's gate. Counting needs a world, so the pins are on the keys, the guards and the call sites.</summary>
	[TestFixture]
	public class HarvRaidGateCount01Test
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

		static int Count(string text, string term) => text.Split(new[] { term }, StringSplitOptions.None).Length - 1;

		[Test]
		public void TheRowKeysFollowTheGateNamesOneToOne()
		{
			var text = RepoFile(Bots + "SquadManagerBotModuleCA.HarvRaidGate.cs");
			var names = Regex.Match(text, @"internal enum HarvRaidGate\s*\{([^}]*)\}").Groups[1].Value
				.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).ToArray();
			var keys = Regex.Matches(Regex.Match(text, @"HarvRaidGateKeys =\s*\{([^}]*)\}").Groups[1].Value, "\"(\\w+)\"")
				.Cast<Match>().Select(m => m.Groups[1].Value).ToArray();

			Assert.That(names, Has.Length.EqualTo(22));
			Assert.That(keys, Is.EqualTo(names.Select(n => Regex.Replace(n, "(?<!^)([A-Z])", "_$1").ToLowerInvariant()).ToArray()));
		}

		[Test]
		public void CountingIsDevOnlyBehindTheRowAndWritesNothingTheBotReads()
		{
			var text = RepoFile(Bots + "SquadManagerBotModuleCA.HarvRaidGate.cs");
			Assert.That(Count(text, "[Conditional(\"CAMEO_DEV_LOGGING\")]"), Is.EqualTo(6), "every method is compiled away in a release build");
			Assert.That(text, Does.Contain("if (!when || !DecisionLogOn || !RaidHarvOn)"));
			Assert.That(text, Does.Contain("const int HarvRaidGateRowTicks = 1500;"));
			Assert.That(text, Does.Contain(".Str(\"topic\", \"raid_harv_gate\")"));
			foreach (var word in new[] { "QueueOrder", "ChangeState", "BotRng", "TargetActor", "raidNextEvalTick =", "RaidObservedEconomy" })
				Assert.That(text, Does.Not.Contain(word), word);
		}

		[Test]
		public void EveryCountPointIsCalledOnce()
		{
			var run = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs");
			var calls = new[]
			{
				"HarvRaidGateEntry(squad, now);",
				"HarvRaidGateSeen(cand != null, sharedTier);",
				"HarvRaidGateCount(HarvRaidGate.NoMovers, movers.Count == 0);",
				"HarvRaidGateCount(HarvRaidGate.Deferred, deferred > 0);",
				"HarvRaidGateCount(HarvRaidGate.RouteHold, firstHold != null);",
				"HarvRaidGateCount(HarvRaidGate.RouteReady);",
				"HarvRaidGateDecision(decision);"
			};

			foreach (var call in calls)
				Assert.That(Count(run, call), Is.EqualTo(1), call);

			Assert.That(run.IndexOf("HarvRaidGateEntry(squad, now);", StringComparison.Ordinal),
				Is.LessThan(run.IndexOf("if (!RaidHarvOn || now < raidNextEvalTick", StringComparison.Ordinal)), "counted before the gate turns the call away");

			Assert.That(Count(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarv.cs"), "HarvRaidGateRecord();"), Is.EqualTo(1), "marked by the candidate pass itself");
			Assert.That(Count(RepoFile(Bots + "SquadManagerBotModuleCA.HarassCap.cs"), "HarvRaidGateCount(HarvRaidGate.SmallHeld);"), Is.EqualTo(1));
			Assert.That(Count(RepoFile(Bots + "SquadManagerBotModuleCA.TargetPick.cs"),
				"HarvRaidGateCount(HarvRaidGate.HarassPick, purpose == TargetPurpose.Harass);"), Is.EqualTo(1));
			Assert.That(Count(RepoFile(Bots + "Squads/States/GroundStatesCA.cs"),
				"HarvRaidGateCount(tryHighValue ? HarvRaidGate.HvRollPass : HarvRaidGate.HvRollMiss, harassHighValue);"), Is.EqualTo(1));
			Assert.That(Count(RepoFile(Bots + "SquadManagerBotModuleCA.DecisionLog.cs"), "DescribeHarvRaidGate(sink, tick);"), Is.EqualTo(1));
		}
	}
}
