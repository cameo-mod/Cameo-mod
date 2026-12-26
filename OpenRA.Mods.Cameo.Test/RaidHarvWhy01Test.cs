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
	// RAID-HARV-WHY-01: the reasons behind route_hold and known_no_candidate in the raid_harv_gate row. Log only, DEV only.
	[TestFixture]
	public class RaidHarvWhy01Test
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

		static int Count(string text, string part)
		{
			var count = 0;
			for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
				count++;

			return count;
		}

		static string[] Quoted(string text, string array) =>
			Regex.Matches(Regex.Match(text, array + @" =\s*\{([^}]*)\}").Groups[1].Value, "\"([^\"]+)\"").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();

		[Test]
		public void EveryHoldTextOfTheRoutePlanHasItsOwnKey()
		{
			var why = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvWhy01.cs");
			var texts = Quoted(why, "HarvRaidHoldTexts");
			var planned = Regex.Matches(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarv.cs"), "plan\\.Hold = \"([^\"]+)\";").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
			Assert.That(planned, Has.Length.EqualTo(8));
			Assert.That(texts, Is.EqualTo(planned), "a new hold text in the route plan needs its key here, else it counts as hold_other");

			var keys = Quoted(why, "HarvRaidWhyKeys");
			Assert.That(keys, Has.Length.EqualTo(13));
			Assert.That(keys.Take(8), Is.EqualTo(texts.Select(t => "hold_" + t.Replace(' ', '_')).ToArray()));
			Assert.That(keys.Skip(8), Is.EqualTo(new[] { "hold_other", "nc_not_seen_now", "nc_owner_unknown", "nc_owner_changed", "nc_other_type" }));
			Assert.That(why, Does.Contain("const int HarvRaidWhyHoldOther = 8;").And.Contain("const int HarvRaidWhyNotSeen = 9;").And.Contain("const int HarvRaidWhyOtherType = 12;"));
		}

		[Test]
		public void TheRecordReasonsAreTheTestsOfTheCandidatePassInItsOrder()
		{
			var pick = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarv.cs");
			Assert.That(pick, Does.Contain("var actor = RaidTargetResolve(seen.ActorId);\n\t\t\t\tHarvRaidWhyRecord(actor, seen);\n\t\t\t\tif (actor == null || seen.Owner == null || actor.Owner != seen.Owner\n"),
				"noted before the pass turns the record away; the pass itself is unchanged");

			var why = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvWhy01.cs");
			var a = why.IndexOf("if (actor == null)", StringComparison.Ordinal);
			var b = why.IndexOf("else if (seen.Owner == null)", StringComparison.Ordinal);
			var c = why.IndexOf("else if (actor.Owner != seen.Owner)", StringComparison.Ordinal);
			var d = why.IndexOf("else if (!RaidHarvObservation.Matches(seen.Harvester, seen.Refinery, actor.Info.HasTraitInfo<HarvesterInfo>(), actor.Info.HasTraitInfo<RefineryInfo>()))", StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThan(0));
			Assert.That(new[] { a, b, c, d }, Is.Ordered.Ascending);
		}

		[Test]
		public void CountedBesideTheTwoGateCountsAndWrittenIntoTheSameRow()
		{
			var run = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs");
			Assert.That(Count(run, "HarvRaidGateSeen(cand != null, sharedTier);\n\t\t\tHarvRaidWhyNoCandidate(cand == null && !sharedTier);"), Is.EqualTo(1));
			Assert.That(Count(run, "HarvRaidGateCount(HarvRaidGate.RouteHold, firstHold != null);\n\t\t\t\tHarvRaidWhyHold(firstHold?.Hold);"), Is.EqualTo(1));
			Assert.That(Count(run, "HarvRaidWhy"), Is.EqualTo(2));

			var gate = RepoFile(Bots + "SquadManagerBotModuleCA.HarvRaidGate.cs");
			Assert.That(Count(gate, "HarvRaidWhyFields(line);"), Is.EqualTo(1));
			Assert.That(gate.IndexOf("HarvRaidWhyFields(line);", StringComparison.Ordinal), Is.LessThan(gate.IndexOf("sink.Commit(line);", StringComparison.Ordinal)));
		}

		[Test]
		public void DevOnlyLogOnlyAndNoDecisionReadsIt()
		{
			var why = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvWhy01.cs");
			Assert.That(Count(why, "[Conditional(\"CAMEO_DEV_LOGGING\")]"), Is.EqualTo(3), "every method a release build can see is compiled away at its call");
			Assert.That(Count(why, "#if CAMEO_DEV_LOGGING"), Is.EqualTo(7), "two usings, the fields, three bodies and the row writer");
			Assert.That(why, Does.Contain("if (hold == null || !DecisionLogOn || !RaidHarvOn)"));
			foreach (var word in new[] { "QueueOrder", "ChangeState", "BotRng", "raidNextEvalTick", "RaidObservedEconomy", "return true", "return false" })
				Assert.That(why, Does.Not.Contain(word), word);

			// The counters are read in one place only: the row writer.
			foreach (var file in new[] { "SquadManagerBotModuleCA.RaidHarv.cs", "SquadManagerBotModuleCA.RaidHarvRun.cs", "SquadManagerBotModuleCA.HarvRaidGate.cs" })
				Assert.That(RepoFile(Bots + file), Does.Not.Contain("harvRaidWhy"), file);
		}
	}
}
