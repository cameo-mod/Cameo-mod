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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// TEAMCLAIM-HALF-01 (Leader, 12-10): the enemy half is a lower tier, never a ban, and an aborted MCV trip releases its team claim.
	/// Static source pins; the behaviour is exercised by the playtest and the MCV suites.
	/// </summary>
	[TestFixture]
	public class TeamClaimHalfTest
	{
		const string Bots = "OpenRA.Mods.Cameo/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		[Test]
		public void EnemyHalfIsATierNotABan()
		{
			var source = RepoFile(Bots + "ExpansionPlannerBotModule.cs");
			Assert.That(source, Does.Contain("var enemyHalfAllowed = false;"));
			Assert.That(source, Does.Contain("if (!enemyHalfAllowed && safe != null && McvSafeSiteInEnemyHalf(safe, f))"));
			Assert.That(source, Does.Not.Contain("if (safe != null && McvSafeSiteInEnemyHalf(safe, f))"), "the hard refusal is gone");
			Assert.That(source, Does.Contain("FieldScore? ownSidePick = null;"), "the own-side probe is kept as a value");
				Assert.That(source, Does.Contain("if (ownSidePick is null)"), "the enemy half opens only when the own side found nothing");
				Assert.That(source, Does.Contain("attempt == 0 && ownSidePick is FieldScore cached"), "the first pick reuses the probe, so Eligible runs once for the own side");
		}

		[Test]
		public void TeamPathIsATierBehindOneSwitch()
		{
			var source = RepoFile(Bots + "ExpansionPlannerBotModule.TeamExpand.cs");
			Assert.That(source, Does.Contain("McvSafeCellInEnemyHalf(halfCtx, candidate, -1)"), "the team-claim path refuses the enemy half through the same test");
			Assert.That(source, Does.Contain("if (pass == 1 && !(TeamClaimHalfOn && halfRefused))"), "pass 1 runs only with the switch on and a refusal in pass 0");
			Assert.That(source, Does.Contain("ranked ??= RankExpansionSites(registry, anchors);"), "the ranked list is computed once and reused by both passes");
			Assert.That(source, Does.Contain("ranked.Any(c => !McvSafeCellInEnemyHalf(tierCtx, c, -1))"), "B1: bids drop the enemy half at the source while an own-side site is ranked");
			Assert.That(source, Does.Contain("enemyHalfAllowed = pass == 1;"));
			Assert.That(source, Does.Contain("TC-HALF team claim refused enemy-half site"), "one DEV-only line per team-claim refusal");

			var planner = RepoFile(Bots + "ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool TeamClaimEnemyHalf = false;"), "off in code");
			Assert.That(planner, Does.Contain("bool TeamClaimHalfOn => Info.TeamClaimEnemyHalf && !ablateTeamClaimHalf.Off(player, AblationIds.TeamClaimEnemyHalf);"));
			Assert.That(planner, Does.Contain("if (TeamClaimHalfOn && safe != null)"), "the RequestMcv probe runs only with the switch on");
			Assert.That(planner, Does.Contain("if (pick is null && safe != null && TeamClaimHalfOn && !enemyHalfAllowed)"), "S1: the enemy half is offered once when every own-side pick was rejected");

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(yaml, Does.Contain("TeamClaimEnemyHalf: true"), "armed in ai.yaml");

			var rows = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(rows, Does.Contain("teamclaim_enemy_half: restraint"));
			Assert.That(rows, Does.Contain("TeamClaimEnemyHalf: true"));

			var ids = RepoFile("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/AblationIds.TeamClaimEnemyHalf.cs");
			Assert.That(ids, Does.Contain("public const string TeamClaimEnemyHalf = \"teamclaim_enemy_half\";"));
		}

		[Test]
		public void AbortedTripReleasesItsTeamClaim()
		{
			var abort = RepoFile(Bots + "ExpansionPlannerBotModule.McvSafe.cs");
			var release = abort.IndexOf("ReleaseMcvLease(mcv.ActorID);", StringComparison.Ordinal);
			var team = abort.IndexOf("ReleaseTeamClaimOnAbort(mcv.ActorID);", StringComparison.Ordinal);
			Assert.That(release, Is.GreaterThan(0));
			Assert.That(team, Is.GreaterThan(release), "the team claim is released on the same abort, after the lease");

			var expandFix = RepoFile(Bots + "ExpansionPlannerBotModule.ExpandFix.cs");
			Assert.That(expandFix, Does.Contain("void ReleaseTeamClaimOnAbort(uint actorId)"));
			Assert.That(expandFix, Does.Contain("!claim.Lease && claim.ActorId == actorId"), "only the team claim, never a lease claim");
		}
	}
}
