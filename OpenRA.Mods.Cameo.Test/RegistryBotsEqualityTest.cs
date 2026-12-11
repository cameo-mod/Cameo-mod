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
	/// REGISTRY-BOTS-01: every GrantConditionOnBotOwner group of tools/ai/increment_switches.yaml names the same Bots as the
	/// matching GrantConditionOnBotOwner block of ^AIDifficulties in mods/cameo/ai/ai.yaml. The groups in KnownDebt do not match
	/// today; they are pinned by name so that a change on either side fails here and needs a decision. Static source pins only.
	/// </summary>
	[TestFixture]
	public class RegistryBotsEqualityTest
	{
		// Known debt (REGISTRY-BOTS-01 decision pending with the Orchestrator): the registry Bots differ from ai.yaml for these groups.
		static readonly string[] KnownDebt =
		{
			"armyfirst", "assaultfanout", "cn3bridgerepair", "cn3deploy", "cn3stealthsquads", "cn4regionroles",
			"garrisoncontest", "plugspawn", "scaletargets",
		};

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
			Regex.Matches(text, @"GrantConditionOnBotOwner@(\w+):\n\s+Bots: ([^\n]+)\n")
				.ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim());

		// ai.yaml: "\t\tBots: ..." under each "\tGrantConditionOnBotOwner@<key>:" block.
		static Dictionary<string, string> AiBots(string text) =>
			Regex.Matches(text, @"\n\tGrantConditionOnBotOwner@(\w+):\n(?:\t\t[^\n]*\n)*?\t\tBots: ([^\n]+)\n")
				.ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim());

		[Test]
		public void EveryRegistryGroupNamesTheSameBotsAsAiYamlExceptTheKnownDebt()
		{
			var registry = RegistryBots(RepoFile("tools/ai/increment_switches.yaml"));
			var yaml = AiBots(RepoFile("mods/cameo/ai/ai.yaml"));
			Assert.That(registry.Count, Is.GreaterThan(0), "the registry has grant groups");
			foreach (var (key, bots) in registry)
			{
				Assert.That(yaml.ContainsKey(key), Is.True, key + ": no GrantConditionOnBotOwner block in ai.yaml");
				if (KnownDebt.Contains(key))
					Assert.That(bots, Is.Not.EqualTo(yaml[key]), key + ": the debt is cleared, remove it from KnownDebt");
				else
					Assert.That(bots, Is.EqualTo(yaml[key]), key + ": registry Bots must equal ai.yaml Bots");
			}
		}

		[Test]
		public void TheKnownDebtIsExactlyTheGroupsThatDiffer()
		{
			var registry = RegistryBots(RepoFile("tools/ai/increment_switches.yaml"));
			var yaml = AiBots(RepoFile("mods/cameo/ai/ai.yaml"));
			var differing = registry.Keys.Where(k => yaml.ContainsKey(k) && registry[k] != yaml[k]).OrderBy(k => k, StringComparer.Ordinal).ToArray();
			Assert.That(differing, Is.EqualTo(KnownDebt.OrderBy(k => k, StringComparer.Ordinal).ToArray()));
		}

		[Test]
		public void TheCn2GroupsNowNameFransbotAndNoobLikeAiYaml()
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
