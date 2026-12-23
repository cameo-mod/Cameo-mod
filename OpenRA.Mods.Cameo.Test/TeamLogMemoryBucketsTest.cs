#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BWM step 5 slice 3 (row bwm_team_log_memory, neutral, telemetry only): the world log writer reads a bot observer's own enemy memory instead of keeping a second memory and a 25-tick world
	// walk for it. Source pins (a world cannot run here); the memory itself (Remembered, the team door) is covered by TeamMemoryWiringTest and BotFogMemory's own tests.
	[TestFixture]
	public sealed class TeamLogMemoryBucketsTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheWriterReadsTheBotsOwnMemoryAndBuildsTheWalkOnlyForTheRest()
		{
			var writer = Source("mods/Cameo/Traits/AiMatchLogWriter.cs");
			var body = writer.Split("void UpdateSeenMemory(World world)")[1].Split("void PopulateSeenActorBuckets(World world)")[0];
			var populate = writer.Split("void PopulateSeenActorBuckets(World world)")[1].Split("internal static bool SignatureChanged")[0];

			Assert.That(body, Does.Match(@"if \(BotMemoryOf\(observer\) != null\)\s*\{\s*signatureMemory.Remove\(observer\);\s*continue;\s*\}"), "a bot observer keeps no second memory");
			Assert.That(body, Does.Match(@"if \(!populatedBuckets\)\s*\{\s*populatedBuckets = true;\s*PopulateSeenActorBuckets\(world\);\s*\}"));
			Assert.That(Regex.Matches(body, @"PopulateSeenActorBuckets\(world\)").Count, Is.EqualTo(1));
			Assert.That(body.IndexOf("BotMemoryOf(observer)", StringComparison.Ordinal),
				Is.LessThan(body.IndexOf("PopulateSeenActorBuckets(world)", StringComparison.Ordinal)), "the bot check comes first");
			Assert.That(body, Does.Match(@"finally\s*\{[\s\S]*?foreach \(var bucket in seenActorsByOwner.Values\)\s*\{\s*bucket.Clear\(\);"));
			Assert.That(body, Does.Contain("bucket.Capacity > BotModules.BotActorBuckets.RetainCapacity"));
			Assert.That(body, Does.Contain("bucket.Capacity = 0;"));
			Assert.That(body, Does.Contain("seenActorsByOwner.TryGetValue(enemy, out var bucket) ? bucket : Array.Empty<Actor>()"));
			Assert.That(body, Does.Contain("memory.Observe(enemy, actors, world.WorldTick);"));
			Assert.That(populate, Does.Contain("foreach (var actor in world.Actors)"));
			Assert.That(populate, Does.Contain("!actor.IsInWorld || actor.IsDead || !actor.Info.HasTraitInfo<IOccupySpaceInfo>()"));
			Assert.That(populate, Does.Contain("bucket.Add(actor);"));

			Assert.That(writer, Does.Contain("BotMemoryOf(observer) is { } botMemory ? botMemory.Remembered(enemy)\n\t\t\t\t: signatureMemory.TryGetValue(observer, out var memory) ? memory.Remembered(enemy) : null;"), "the seam answers the bot's memory first");
			Assert.That(writer, Does.Contain("internal static BotModules.BotFogMemory BotMemoryOf(OpenRA.Player observer) =>\n\t\t\tobserver.PlayerActor?.TraitOrDefault<BotModules.MasterAiBotModule>()?.LogMemory;"));
		}

		[Test]
		public void TheBotSideIsGatedByTheInfoFlagTheRowTheModuleAndFoggedObservation()
		{
			var master = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(master, Does.Contain("public readonly bool TeamLogMemory01 = false;"), "off in code");
			Assert.That(master, Does.Contain("internal BotFogMemory LogMemory => Info.TeamLogMemory01 && !IsTraitDisabled && Info.UseFoggedObservation && player.Shroud != null\n\t\t\t&& !ablateTeamLogMemory.Off(player, AblationIds.TeamLogMemory) ? Situation?.FogMemory : null;"));
			Assert.That(master, Does.Contain("_ = ablateTeamLogMemory.Off(player, AblationIds.TeamLogMemory); // LATCH-LOAD-01"), "latched at creation, not from the logging path");
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.TeamMemory.cs"), Does.Contain("public const string TeamLogMemory = \"bwm_team_log_memory\";"));
		}

		[Test]
		public void TheRowIsArmedOnceAndRegisteredAsNeutral()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, Regex.Escape("\t\tTeamLogMemory01: true")).Count, Is.EqualTo(1), "armed once, beside TeamRegions01");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  bwm_team_log_memory: neutral"), "the class row");
			Assert.That(switches, Does.Contain("\n  bwm_team_log_memory:               # BOT-WORLD-MODEL-01 step 5 slice 3."), "the group row");
			Assert.That(switches, Does.Contain("    MasterAiBotModule:\n      TeamLogMemory01: true\n  bwm_team_regions:"), "the group maps to the Info field");
			Assert.That(new MasterAiBotModuleInfo().TeamLogMemory01, Is.False, "off in code");
		}
	}
}
