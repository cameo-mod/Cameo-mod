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
