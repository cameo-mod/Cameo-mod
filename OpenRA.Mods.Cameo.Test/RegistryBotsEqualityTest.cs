#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// REGISTRY-BOTS-01 (superset rule, Orchestrator ruling): arming a group must never take a module away from a bot that has
	/// it today. Every GrantConditionOnBotOwner group of tools/ai/increment_switches.yaml names a superset of the Bots of the
	/// matching GrantConditionOnBotOwner block of ^AIDifficulties in mods/cameo/ai/ai.yaml. Extra registry tiers are the
	/// switch-on target and are allowed. Static source pins only.
	/// </summary>
	[TestFixture]
	public class RegistryBotsEqualityTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative));
		}

		// Registry: "      Bots: ..." under each "    GrantConditionOnBotOwner@<key>:" line of the groups section.
		static Dictionary<string, string> RegistryBots(string text) =>
			Regex.Matches(text, @"^\s+GrantConditionOnBotOwner@(\w+):\n\s+Bots: ([^\n]+)$", RegexOptions.Multiline)
				.ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim());

		// ai.yaml: "\t\tBots: ..." under each "\tGrantConditionOnBotOwner@<key>:" block. Anchored per line, so no block eats its neighbour's newline.
		static Dictionary<string, string> AiBots(string text) =>
			Regex.Matches(text, @"^\tGrantConditionOnBotOwner@(\w+):\n(?:\t\t[^\n]*\n)*?\t\tBots:[ \t]*([^\n]*)$", RegexOptions.Multiline)
				.ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim());

		static string[] Members(string bots) =>
			bots.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

		[Test]
		public void EveryHeaderHasABotsLineSoNoBlockIsSkipped()
		{
			var registryText = RepoFile("tools/ai/increment_switches.yaml");
			var yamlText = RepoFile("mods/cameo/ai/ai.yaml");
			var registryHeaders = Regex.Matches(registryText, @"^\s+GrantConditionOnBotOwner@\w+:", RegexOptions.Multiline).Count;
			var yamlHeaders = Regex.Matches(yamlText, @"^\tGrantConditionOnBotOwner@\w+:", RegexOptions.Multiline).Count;
			Assert.That(RegistryBots(registryText).Count, Is.EqualTo(registryHeaders), "every registry grant header has a Bots line");
			Assert.That(AiBots(yamlText).Count, Is.EqualTo(yamlHeaders), "every ai.yaml grant header has a Bots line");
			Assert.That(registryHeaders, Is.GreaterThan(0));
		}

		[Test]
		public void EveryRegistryGroupIsASupersetOfItsAiYamlBots()
		{
			var registry = RegistryBots(RepoFile("tools/ai/increment_switches.yaml"));
			var yaml = AiBots(RepoFile("mods/cameo/ai/ai.yaml"));
			Assert.That(registry.Count, Is.GreaterThan(0), "the registry has grant groups");
			foreach (var (key, bots) in registry)
			{
				Assert.That(yaml.ContainsKey(key), Is.True, key + ": no GrantConditionOnBotOwner block in ai.yaml");
				var have = Members(bots);
				foreach (var member in Members(yaml[key]))
					Assert.That(have, Does.Contain(member), key + ": the registry must keep " + member + " (superset rule)");
			}
		}

		[Test]
		public void TheCn2GroupsNameFransbotAndNoobLikeAiYaml()
		{
			var registry = RegistryBots(RepoFile("tools/ai/increment_switches.yaml"));
			var yaml = AiBots(RepoFile("mods/cameo/ai/ai.yaml"));
			Assert.That(registry["cn2unitrepair"], Is.EqualTo(yaml["cn2unitrepair"]));
			Assert.That(registry["cn2garrison"], Is.EqualTo(yaml["cn2garrison"]));
			Assert.That(registry["cn2unitrepair"], Does.StartWith("fransbot, noob, "));
		}

		[Test]
		public void QuakeTankIsGoneFromTheBaseSendUnitToAttackList()
		{
			// No such actor exists and the D2k rule is commented out; the list is empty, the same shape as the chrono instance.
			Assert.That(RepoFile("mods/cameo/ai/ai.yaml"), Does.Not.Contain("quake_tank:"));
		}
	}
}
