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
	public sealed class TeamLogMemoryTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheWriterReadsTheBotsOwnMemoryAndBuildsTheWalkOnlyForTheRest()
		{
			var writer = Source("mods/Cameo/Traits/AiMatchLogWriter.cs");
			var body = writer.Split("void UpdateSeenMemory(World world)")[1].Split("internal static bool SignatureChanged")[0];

			Assert.That(body, Does.Contain("if (BotMemoryOf(observer) != null)\n\t\t\t\t{\n\t\t\t\t\tsignatureMemory.Remove(observer);\n\t\t\t\t\tcontinue;\n\t\t\t\t}"), "a bot observer keeps no second memory");
			Assert.That(body, Does.Contain("byOwner ??= world.Actors.Where("), "the world walk is built at the first observer that still needs it");
			Assert.That(body, Does.Not.Contain("var byOwner = world.Actors"), "no eager walk");
			Assert.That(body.IndexOf("BotMemoryOf(observer)", StringComparison.Ordinal), Is.LessThan(body.IndexOf("byOwner ??=", StringComparison.Ordinal)), "the bot check comes first");
			Assert.That(body, Does.Contain("memory.Observe(enemy, byOwner.GetValueOrDefault(enemy, Array.Empty<Actor>()), world.WorldTick);"), "the old path for a non-bot observer is unchanged");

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
