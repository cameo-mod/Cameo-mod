#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the
 * License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class RaidHarvExpansionTargetsTest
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
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}

		static string Flat(string text) => Regex.Replace(text, @"\s+", " ");

		[Test]
		public void OnlyObservedKindsMatchingTheVisibleLiveActorAreRaidCandidates()
		{
			Assert.That(RaidHarvObservation.Matches(true, false, true, false), Is.True, "observed harvester");
			Assert.That(RaidHarvObservation.Matches(false, true, false, true), Is.True, "observed refinery");
			Assert.That(RaidHarvObservation.Matches(true, false, false, true), Is.False, "stale or mismatched type");
			Assert.That(RaidHarvObservation.Matches(false, true, true, false), Is.False, "a refinery record cannot promote a harvester");
			Assert.That(RaidHarvObservation.Matches(false, false, true, true), Is.False, "unobserved economy actor");
			Assert.That(RaidHarvObservation.Matches(true, true, false, false), Is.False, "observed labels alone are insufficient");
		}

		[Test]
		public void CandidateResolutionIsVisibleFirstAndBindsObservedOwnerAndType()
		{
			var source = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarv.cs");
			var resolver = Between(source, "internal Actor RaidTargetResolve(uint id)", "List<BotObservedEnemy> RaidObservedEconomy()");
			Assert.That(resolver, Does.Contain("!actor.CanBeViewedByPlayer(Player)"));
			Assert.That(resolver.IndexOf("CanBeViewedByPlayer", StringComparison.Ordinal), Is.LessThan(resolver.IndexOf("actor.Owner", StringComparison.Ordinal)));

			var pick = Between(source, "internal RaidCandidate? RaidPickCandidate(WPos from)", "/// <summary>\n\t\t/// The lane aim of a lost target");
			Assert.That(pick, Does.Contain("if (!seen.Harvester && !seen.Refinery)"));
			Assert.That(pick, Does.Contain("var actor = RaidTargetResolve(seen.ActorId);"));
			Assert.That(pick, Does.Contain("seen.Owner == null || actor.Owner != seen.Owner"));
			Assert.That(pick, Does.Contain("RaidHarvObservation.Matches(seen.Harvester, seen.Refinery"));
			Assert.That(pick.IndexOf("RaidTargetResolve(seen.ActorId)", StringComparison.Ordinal), Is.LessThan(pick.IndexOf("actor.Info.HasTraitInfo", StringComparison.Ordinal)), "type fields are read only after visible resolution");
		}

		[Test]
		public void RefineriesUseTheExistingBoundedRaidAndKeepTheSwitchOffArm()
		{
			var run = RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs");
			Assert.That(run, Does.Contain("actor.Info.HasTraitInfo<RefineryInfo>()"));
			Assert.That(run, Does.Contain("RaidIsEconomyTarget(actor)"));
			Assert.That(run, Does.Contain("if (!RaidIsEconomyTarget(actor))"));
			Assert.That(run, Does.Contain("if (!RaidHarvOn || now < raidNextEvalTick || !RaidSquadQuiet(squad)"));
			Assert.That(run, Does.Contain("RaidPlanRoute(movers, cand.Cell, ceiling)"));
			Assert.That(run, Does.Contain("RaidHarvPackage.TrySelect(offers, req, Info.HarassMinUnits, out var package)"));

			var pick = RepoFile(Bots + "SquadManagerBotModuleCA.TargetPick.cs");
			Assert.That(Flat(pick), Does.Contain("if (RaidHarvOn) { var visibleShared = RaidTargetResolve(shared.ActorID); if (visibleShared == null) return false; if (RaidIsEconomyTarget(visibleShared)) return TryRaidHarvPick(squad, true); squad.TargetActor = visibleShared; return true; }"));
			var team = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var flatTeam = Flat(team);
			Assert.That(flatTeam, Does.Contain("if (RaidHarvOn) { var visibleShared = RaidTargetResolve(team.HarassTargetId); if (visibleShared == null) return;"));
			Assert.That(flatTeam, Does.Contain("IsPreferredObservedEnemyUnit(visibleShared) && !RaidIsEconomyTarget(visibleShared)"));
			Assert.That(flatTeam.IndexOf("RaidTargetResolve(team.HarassTargetId)", StringComparison.Ordinal), Is.LessThan(flatTeam.IndexOf("RaidIsEconomyTarget(visibleShared)", StringComparison.Ordinal)));

			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.RaidHarv.cs");
			Assert.That(info, Does.Contain("RaidHarvEnabled = false;"), "feature remains off in code by default");
		}
	}
}
