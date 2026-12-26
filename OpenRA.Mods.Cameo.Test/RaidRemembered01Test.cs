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

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RAID-REMEMBERED-01: a harvester raid toward a remembered refinery. The launch and the step need a world, so the order of the picks, the fog rules and the switch are pinned in the source.</summary>
	[TestFixture]
	public class RaidRemembered01Test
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

		static string Flat(string text) => Regex.Replace(text, @"\s+", " ");

		static int Count(string text, string term) => text.Split(new[] { term }, StringSplitOptions.None).Length - 1;

		[Test]
		public void TheRowIsOffInCodeAndArmedInTheSixBlocksOnly()
		{
			Assert.That(new SquadManagerBotModuleCAInfo().RaidRememberedEnabled, Is.False);
			Assert.That(AblationIds.RaidRemembered, Is.EqualTo("raid_remembered"));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var classic = yaml.IndexOf("SquadManagerBotModuleCA@classic:", StringComparison.Ordinal);
			Assert.That(classic, Is.GreaterThan(0));
			Assert.That(Count(yaml[..classic], "\n\t\tRaidRememberedEnabled: true\n"), Is.EqualTo(6));
			Assert.That(yaml[classic..], Does.Not.Contain("RaidRemembered"), "classic untouched");
		}

		[Test]
		public void AVisibleTargetAlwaysGoesFirstAndBothUseTheSameEvaluation()
		{
			var run = Flat(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs"));
			Assert.That(run, Does.Contain("if (cand == null) return !sharedTier && TryRaidRemembered(squad, raidPickEconomy, now);"), "only after the visible pick found nothing");
			Assert.That(run, Does.Contain("return RaidEvaluateGoal(picker, cand, actor, now);"), "a visible target runs the same evaluation");

			var memory = RepoFile(Bots + "SquadManagerBotModuleCA.RaidRemembered.cs");
			Assert.That(memory, Does.Contain("RaidEvaluateGoal(squad, cand.Value, null, now)"), "same size gate, risk gate and route search");
			foreach (var word in new[] { "GetActorById", "World.Actors", "ActorsHavingTrait", "FindActorsInCircle", "RaidPlanRoute(", "FindPath" })
				Assert.That(memory, Does.Not.Contain(word), word);
		}

		[Test]
		public void TheRememberedPickReadsTheListTheVisiblePickFetched()
		{
			var pick = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarv.cs");
			Assert.That(pick, Does.Contain("var economy = RaidObservedEconomy();\n\t\t\traidPickEconomy = economy;\n\t\t\tforeach (var seen in economy)"));

			var memory = RepoFile(Bots + "SquadManagerBotModuleCA.RaidRemembered.cs");
			Assert.That(memory, Does.Contain("var lane = RaidLaneAim(economy);"));
			Assert.That(memory, Does.Contain("foreach (var seen in economy)"));
			Assert.That(memory, Does.Not.Contain("RaidObservedEconomy("), "no second fetch from the providers");
			Assert.That(memory, Does.Not.Contain("RaidLaneAim()"), "that overload fetches again");
		}

		[Test]
		public void TheSightingKeepsItsAgeAndWaitsOutTheBackOff()
		{
			Assert.That(new SquadManagerBotModuleCAInfo().RaidRememberedMaxAgeTicks, Is.EqualTo(7500));

			var memory = Flat(RepoFile(Bots + "SquadManagerBotModuleCA.RaidRemembered.cs"));
			Assert.That(memory, Does.Contain("now - seen.LastSeenTick > Info.RaidRememberedMaxAgeTicks"), "too old is no goal");
			Assert.That(memory, Does.Contain("(raidRememberedTried.TryGetValue(seen.ActorId, out var tried) && seen.LastSeenTick <= tried.Seen && now < tried.RetryAt)"), "the same sighting waits");
			Assert.That(memory, Does.Contain("frozen.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0, seen.LastSeenTick);"), "the candidate carries the real tick");

			var run = Flat(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs"));
			Assert.That(run, Does.Contain("if (run.Remembered) raidRememberedTried[cand.TargetId] = (cand.SeenTick, now + RaidValue(RaidKey.IncidentDecay));"), "used at launch for the back-off only");
		}

		[Test]
		public void ASeenEmptyCellEndsTheGoal()
		{
			Assert.That(RaidRememberedGoal.Judge(false, true, 10, 1000), Is.EqualTo(RaidRememberedStep.SeenEmpty));
			Assert.That(RaidRememberedGoal.Judge(false, true, 1001, 1000), Is.EqualTo(RaidRememberedStep.SeenEmpty), "what is seen counts, also after the time limit");
		}

		[Test]
		public void ASeenTargetIsFound()
		{
			Assert.That(RaidRememberedGoal.Judge(true, true, 10, 1000), Is.EqualTo(RaidRememberedStep.Found));
			Assert.That(RaidRememberedGoal.Judge(true, false, 1001, 1000), Is.EqualTo(RaidRememberedStep.Found), "the target beats the cell and the clock");
		}

		[Test]
		public void AnUnseenCellIsWalkedToAndIsNotVerifiedWhenTheTimeRunsOut()
		{
			Assert.That(RaidRememberedGoal.Judge(false, false, 1000, 1000), Is.EqualTo(RaidRememberedStep.Walk));
			Assert.That(RaidRememberedGoal.Judge(false, false, 1001, 1000), Is.EqualTo(RaidRememberedStep.NotVerified));
		}

		[Test]
		public void EachEndingDoesItsOwnThingAndNotVerifiedIsNotMarkedEmpty()
		{
			var memory = Flat(RepoFile(Bots + "SquadManagerBotModuleCA.RaidRemembered.cs"));
			Assert.That(memory, Does.Contain("RaidRememberedGoal.Judge(actor != null, Player.Shroud.IsVisible(run.LastSeenCell), now - run.LastSeenTick, run.LaunchEtaTicks + RaidValue(RaidKey.LostRecon));"), "the cell must be in view");
			Assert.That(memory, Does.Contain("case RaidRememberedStep.Found: run.Remembered = false; return false;"), "from now on an ordinary raid");
			Assert.That(memory, Does.Contain("default: RaidTravelStep(squad, run, movers, leadCell, now); return true;"), "walk on to see it");

			var empty = Between(memory, "case RaidRememberedStep.SeenEmpty:", "case RaidRememberedStep.NotVerified:");
			Assert.That(empty, Does.Contain("raidRememberedTried[run.TargetId] = (now, int.MaxValue);"), "only a newer sighting is a new memory");
			Assert.That(empty, Does.Contain("RaidAdvance(squad, run, RaidEvent.ReconBudgetUsed, now);"), "normal release, no recon");

			var unverified = Between(memory, "case RaidRememberedStep.NotVerified:", "default:");
			Assert.That(unverified, Does.Contain("RaidIncident(squad, run, leadCell, now, \"not_verified\", false);"), "home, no incident memory");
			Assert.That(unverified, Does.Contain("(tried.Seen, Math.Max(tried.RetryAt, now + RaidValue(RaidKey.IncidentDecay)));"), "tried again after the back-off; a goal another squad saw empty stays spent");
			Assert.That(unverified, Does.Not.Contain("int.MaxValue"), "not marked empty");
		}

		[Test]
		public void TheRememberedTravelStepRunsBeforeTheTravelRules()
		{
			var run = Flat(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs"));
			const string Step = "if (run.Remembered && RaidRememberedTravel(squad, run, actor, movers, leadCell, now)) return;";
			Assert.That(run, Does.Contain(Step));
			Assert.That(run.IndexOf(Step, StringComparison.Ordinal), Is.LessThan(run.IndexOf("switch (run.Phase) {", StringComparison.Ordinal)));
			Assert.That(run, Does.Contain("Remembered = target == null, LaunchEtaTicks = plan.EtaTicks,"));
		}

		[Test]
		public void ARememberedRaidIsLoggedFromTheFrozenOwnerAndGivesNoLostReconSample()
		{
			var log = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvLog.cs");
			Assert.That(log, Does.Contain("var owner = target != null ? target.Owner : run.Remembered ? Player.FrozenActorLayer?.FromID(cand.TargetId)?.Owner : null;"));
			Assert.That(log, Does.Contain("if (next == RaidPhase.LostRecon && run.Phase != RaidPhase.LostRecon && !run.Remembered)"), "a goal that was never seen was not lost");

			var run = Flat(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs"));
			Assert.That(run, Does.Contain("\"remembered id=\" + cand.TargetId + \" cell=\" + cand.Cell"), "the id and cell are in the launch row");
		}

		[Test]
		public void TheLaunchRowAndTheReleaseRowCarryOneRaidId()
		{
			var run = Flat(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs"));
			Assert.That(run, Does.Contain("+ \" raid=\" + cand.TargetId + \"@\" + now, RaidPathThreatOn ? RaidRoute.MaxThreat(plan.Waypoints, RaidPathThreatAt) : -1);"), "the launch row (MATCH_LOG_ROWS_01 added the route threat after it)");
			Assert.That(run, Does.Contain("+ \" raid=\" + run.TargetId + \"@\" + run.StartTick);"), "the release row");
			Assert.That(run, Does.Contain("PackageValue = packageValue, StartTick = now,"), "both are the launch tick");
		}

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			var end = start < 0 ? -1 : text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), from + " .. " + to);
			return text[start..end];
		}
	}
}
