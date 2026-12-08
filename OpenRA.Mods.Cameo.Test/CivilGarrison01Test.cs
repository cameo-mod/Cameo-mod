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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// CIVIL-GARRISON-01 (USER playtest 12-07, 1v1 Nuclear Winter: the neutral civilian garrisons were never taken). The BDL showed GarrisonDefenseBotModule on with zero orders
	/// (it mans OWN buildings only), GarrisonContestBotModule off (its condition garrison_contest was granted to fransbot only) and the CA loader off (yielded to the two).
	/// The grant now covers every genericbot tier except noob, and the module has its ablation row.
	/// </summary>
	[TestFixture]
	public sealed class CivilGarrison01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string[] Grant()
		{
			var m = Regex.Match(Source("packaging/ai.yaml"), @"GrantConditionOnBotOwner@garrisoncontest:\n\t\tCondition: garrison_contest\n\t\tBots: ([^\n]+)\n");
			Assert.That(m.Success, Is.True, "the garrison_contest grant");
			return m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
		}

		[Test]
		public void TheGrantCoversEveryGenericbotTierBelowNoobAndNotClassic()
		{
			var bots = Grant();
			var tiers = new[]
			{
				"easiest", "veryeasy", "easy", "medium", "hard", "veryhard", "brutal", "challenger", "unbeatable", "cameogod",
				"exploit_rush", "exploit_turtle", "exploit_guerrilla", "exploit_expansion", "exploit_steamroller", "exploit_tech",
			};
			Assert.That(bots, Does.Contain("fransbot"), "the old arm stays");
			foreach (var tier in tiers)
				Assert.That(bots, Does.Contain(tier), tier);
			Assert.That(bots.Any(b => b.Contains("classic", StringComparison.OrdinalIgnoreCase)), Is.False);
		}

		[Test]
		public void TheModuleKeepsItsSwitchTheLoaderStillYieldsAndTheRowGatesTheScan()
		{
			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("RequiresCondition: genericbot && garrison_contest"));
			Assert.That(yaml, Does.Contain("RequiresCondition: classicbot || (genericbot && !garrison_contest && !cn2_garrison_defense)"));
			Assert.That(AblationIds.GarrisonContest, Is.EqualTo("gc_garrison_contest"));
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("if (ablateGarrisonContest.Off(player, AblationIds.GarrisonContest))\n\t\t\t\treturn;"));
		}

		[Test]
		public void TheTwoPerPassScansAreTraitIndexedNotWorldWide()
		{
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("var buildings = world.ActorsHavingTrait<Building>()"), "the frontier anchor");
			Assert.That(src, Does.Contain("var capable = world.ActorsHavingTrait<Garrisoner>()"), "the walker pool");
			Assert.That(src, Does.Not.Contain("var pool = world.Actors\n"), "no world-wide owner scan is left");
		}

		[Test]
		public void TheContestNeverReadsTheLiveStateOfAnUnseenGarrison()
		{
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Not.Contain("Shroud.IsExplored").And.Not.Contain("shroud.IsExplored"), "explored is not seen");
			Assert.That(src, Does.Contain("a.CanBeViewedByPlayer(player)"));
			Assert.That(src, Does.Contain("player.FrozenActorLayer"));
		}

		[Test]
		public void TheLiveCapacityCheckDoesNotCountTheOccupantsTwice()
		{
			// CHATGPT S6 F1: Garrisonable.HasSpace(weight) already adds TotalWeight and the reserved weight, so passing TotalWeight again double counted.
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("garrisonable.HasSpace(used + extra)"));
			Assert.That(src, Does.Not.Contain("TotalWeight"), "the engine call adds the occupants itself");
		}

		[Test]
		public void TheCandidateSetComesFromTheSeenAndTheRememberedNeverFromTheLiveListOfAnUnseenBuilding()
		{
			// CHATGPT S6 fog P0: a building destroyed while unseen must stay a candidate (its frozen record) until the seat looks again.
			// Seen buildings are the only live reads; every other candidate is a frozen record under fog (Visible = under fog, record is the knowledge).
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("FrozenActorsInCircle(world, world.Map.CenterOfCell(anchorCell)"), "remembered candidates come from the frozen layer");
			Assert.That(src, Does.Contain("if (!fa.Visible || listed.Contains(fa.ID))"), "only records under fog, never a record of a building in view");
			Assert.That(src, Does.Contain("if (!a.CanBeViewedByPlayer(player))\n\t\t\t\t\tcontinue;"), "the live list is read only for buildings in view");
			Assert.That(src, Does.Contain("Target.FromFrozenActor(garrison.Frozen)"), "the claim of a remembered building is ordered on its record");
			Assert.That(src, Does.Not.Contain("observed[a.ActorID]"), "no live-actor candidate map is left");
		}
	}
}
