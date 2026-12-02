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
			var resolver = Between(source, "internal RaidSharedTargetStatus RaidSharedTargetResolve(uint id, out Actor visible)", "internal Actor RaidTargetResolve(uint id)");
			Assert.That(resolver, Does.Contain("!actor.CanBeViewedByPlayer(Player)"));
			Assert.That(resolver, Does.Contain("if (actor == null)\n\t\t\t\treturn RaidSharedTargetStatus.Unseen;"), "an absent actor for a nonzero shared id is unresolved, not proof of hidden death");
			Assert.That(resolver, Does.Contain("if (!actor.CanBeViewedByPlayer(Player))\n\t\t\t\treturn RaidSharedTargetStatus.Unseen;"), "hidden live and absent actor ids share the unresolved status");
			Assert.That(resolver.IndexOf("CanBeViewedByPlayer", StringComparison.Ordinal), Is.LessThan(resolver.IndexOf("actor.IsDead", StringComparison.Ordinal)));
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
			var sharedTier = Between(pick, "bool TargetSharedHarassFor(SquadCA squad)", "/// <summary>The team's live joint harass target");
			var flatSharedTier = Flat(sharedTier);
			Assert.That(flatSharedTier, Does.Contain("var status = RaidSharedTargetResolve(team.HarassTargetId, out var visibleShared);"));
			Assert.That(flatSharedTier, Does.Contain("if (status == RaidSharedTargetStatus.Unseen) return false;"));
			Assert.That(flatSharedTier, Does.Contain("status is RaidSharedTargetStatus.Missing or RaidSharedTargetStatus.Gone"), "only no-id or visible invalidity clears immediately");
			Assert.That(flatSharedTier.IndexOf("RaidSharedTargetResolve", StringComparison.Ordinal), Is.LessThan(flatSharedTier.IndexOf("IsPreferredObservedEnemyUnit(visibleShared)", StringComparison.Ordinal)));
			Assert.That(flatSharedTier.IndexOf("RaidSharedTargetResolve", StringComparison.Ordinal), Is.LessThan(flatSharedTier.IndexOf("HarassSharedTarget()", StringComparison.Ordinal)), "row-on route resolves before legacy helper use");
			Assert.That(flatSharedTier, Does.Contain("if (RaidIsEconomyTarget(visibleShared)) return TryRaidHarvPick(squad, true);"));
			var sharedHelper = Flat(Between(pick, "internal Actor HarassSharedTarget()", "// A pick never replaces a live shared target"));
			Assert.That(sharedHelper.IndexOf("RaidSharedTargetResolve", StringComparison.Ordinal), Is.LessThan(sharedHelper.IndexOf("IsPreferredObservedEnemyUnit(visible)", StringComparison.Ordinal)), "the row-on helper also gates live predicates behind visibility");
			var publish = Flat(Between(pick, "void HarassPublish(Actor pick)", "bool TargetHighValueFor("));
			Assert.That(publish.IndexOf("RaidSharedTargetResolve", StringComparison.Ordinal), Is.LessThan(publish.IndexOf("IsPreferredObservedEnemyUnit(visible)", StringComparison.Ordinal)), "publishing cannot inspect a hidden shared actor");
			Assert.That(publish, Does.Contain("if (status == RaidSharedTargetStatus.Unseen) return;"), "an unseen assignment is preserved");
			var team = RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var flatTeam = Flat(team);
			Assert.That(flatTeam, Does.Contain("var status = RaidSharedTargetResolve(team.HarassTargetId, out var visibleShared); if (status == RaidSharedTargetStatus.Unseen) return;"));
			Assert.That(flatTeam, Does.Contain("status is RaidSharedTargetStatus.Missing or RaidSharedTargetStatus.Gone"));
			Assert.That(flatTeam, Does.Contain("if (status == RaidSharedTargetStatus.Unseen) return;"), "hidden and absent nonzero ids remain until HarassLive expires");
			Assert.That(flatTeam.IndexOf("RaidSharedTargetResolve(team.HarassTargetId)", StringComparison.Ordinal), Is.LessThan(flatTeam.IndexOf("IsPreferredObservedEnemyUnit(visibleShared)", StringComparison.Ordinal)));
			Assert.That(flatTeam, Does.Contain("TeamLeadCA.HarassLive(now, team.HarassTick, Info.TeamLeadHarassTicks)"), "unseen assignments have a deterministic TTL expiry");

			var info = RepoFile(Bots + "SquadManagerBotModuleCAInfo.RaidHarv.cs");
			Assert.That(info, Does.Contain("RaidHarvEnabled = false;"), "feature remains off in code by default");
		}
	}
}
