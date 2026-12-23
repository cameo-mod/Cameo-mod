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
	/// TEAM-REPUSH-01 step 2 (a): the DEV row guard_lend_why. Text pins: it only logs, it is called once from the blob count, and it changes no line of the lend itself.
	/// </summary>
	[TestFixture]
	public class GuardLendWhy01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheRowIsDevOnlyAndOnlyReads()
		{
			var why = RepoFile(Bots + "SquadManagerBotModuleCA.GuardLendWhy.cs");
			Assert.That(why, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid GuardLendWhy(BotProtectionRequest? request, TeamLeadOrder open)\n\t\t{\n#if CAMEO_DEV_LOGGING\n"));
			Assert.That(DevBlockScan.ForbiddenCalls(why), Is.Empty, "no order, claim, release, lend or lease call inside the DEV block");
			foreach (var banned in new[] { "FindClosestEnemy", "FindActorsInCircle", "World.Actors", "ActorsWithTrait", "Random", "TeamLeadJoinable(u)", "ArmyGuardPick(", ".Add(", ".Remove(", ".Clear(" })
				Assert.That(why, Does.Not.Contain(banned), "reads only, no scan (" + banned + ")");

			Assert.That(why, Does.Not.Contain("unitsHangingAroundTheBase"), "no pool-list mention: PoolListMentionsPerFileAreFrozen counts them per file");
			Assert.That(why, Does.Contain("TeamLeadJoinableRead(u)"), "the counting read, without the Idle claim");
			foreach (var reason in new[] { "lend_off", "lent_this_order", "no_guard", "liveness_squad", "\"state\"", "sized_hold_off", "no_urgency", "emergency", "rally_held", "need_not_covered", "lendable", "none_at_home", "not_joinable" })
				Assert.That(why, Does.Contain(reason));

			foreach (var field in new[] { "threat_home", "threat_predicted", "threat_target", "request_value", "need", "keep", "floor_units", "radius_cells", "outside_radius" })
				Assert.That(why, Does.Contain("\"" + field + "\""));
		}

		[Test]
		public void TheLendItselfIsUntouched()
		{
			var wiring = RepoFile(Bots + "SquadManagerBotModuleCA.GuardLend.cs");
			Assert.That(wiring, Does.Contain("\t\t{\n\t\t\tGuardLendWhy(SelectProtectionRequest(), TeamLeadOpenOrder()); //"), "the first line of the blob count; the arguments vanish in Release");
			Assert.That(wiring.Split(new[] { "GuardLendWhy(" }, StringSplitOptions.None).Length, Is.EqualTo(2), "one call");
			Assert.That(wiring, Does.Contain("if (!ArmyGuardLendOn || ArmyGuardLentFor(TeamLeadOpenOrder()) || !ArmyGuardPick(out _))\n\t\t\t\treturn;"));
		}
	}
}
