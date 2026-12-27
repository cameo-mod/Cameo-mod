#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// TECH-ALL-01 (Opus 11-24): MiniYaml is last-writer-wins on a scalar, so a per-faction pack line `TechChainTypes: a, b` on the shared BaseBuilderBotModuleCA@generic kept only ONE
	// faction's tech chain (radar + tech centre) exempt from the army-share vote: the Ixian T1 stall (designer-tech-progression-never-blocked). One central list; the packs carry no scalar.
	// Also: the genericbot SquadManager personality blocks carried a zerg-only ConstructionYardTypes, so every other faction had no yard for rally/defend centres.
	[TestFixture]
	public sealed class TechAll01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static System.Collections.Immutable.ImmutableArray<MiniYamlNode> Player() => MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;

		static string[] List(System.Collections.Immutable.ImmutableArray<MiniYamlNode> nodes, string key) =>
			nodes.Single(n => n.Key == key).Value.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

		// each faction's (radar, tech centre) pair as the packs declared them before TECH-ALL-01
		static readonly string[][] Pairs =
		[
			["td_gdi_communicationscenter", "td_gdi_advancedcommunicationscenter"],
			["td_nod_communicationscenter", "td_nod_templeofnod"],
			["ra1_allies_radardome", "ra1_allies_techcenter"],
			["ra1_soviets_radardome", "ra1_soviets_techcenter"],
			["japan_japaneseradararray", "japan_japanesetechcenter"],
			["ixian_outpost", "ixian_ixresearchcenter"],
			["atreides_outpost", "atreides_ixresearchcenter"],
			["corrino_outpost", "corrino_ixresearchcenter"],
			["harkonnen_outpost", "harkonnen_ixresearchcenter"],
			["ordos_outpost", "ordos_ixresearchcenter"],
			["ra2_allies_airforcecommandhq", "ra2_allies_battlelab"],
			["ra2_soviets_radar", "ra2_soviets_battlelab"],
			["yuri_psychicsensor", "yuri_battlelab"],
			["asianalliance_radar", "asianalliance_battlelab"],
			["steelconsortium_consortiumradar", "steelconsortium_consortiumbattlelab"],
			["futuretech_transmissioncenter", "futuretech_battlelab"],
			["naxis_radar", "naxis_techcenter"],
			["schwarzermond_radar", "schwarzermond_techcenter"],
			["latinsyndicate_latinempradar", "latinsyndicate_spycenter"],
			["tkm_observationvan", "tkm_techcenter"],
			["protoss_cyberneticscore", "protoss_templararchives"],
			["terran_starport", "terran_sciencefacility"],
			["cabal_radar", "cabal_techcenter"],
			["forgotten_radar", "forgotten_church"],
			["ts_gdi_radar", "ts_gdi_techcenter"],
			["ts_nod_radar", "ts_nod_techcenter"],
			["scrin_nerve_center", "scrin_technology_assembler", "scrin_stasis_chamber"],
			["plymouth_lab_standard", "plymouth_lab_advanced"],
			["eden_lab_standard", "eden_lab_advanced"],
		];

		[Test]
		public void TheCentralTechChainListHoldsEveryFactionsPair()
		{
			var generic = Player().Single(n => n.Key == "BaseBuilderBotModuleCA@generic").Value.Nodes;
			var list = List(generic, "TechChainTypes");
			foreach (var pair in Pairs)
				foreach (var name in pair)
					Assert.That(list, Does.Contain(name), name);

			// the six the user named, explicitly
			foreach (var name in new[] { "td_gdi_communicationscenter", "td_nod_communicationscenter", "ra1_allies_radardome", "ra1_soviets_radardome",
				"japan_japaneseradararray", "ixian_outpost", "ixian_ixresearchcenter" })
				Assert.That(list, Does.Contain(name), name);

			Assert.That(list.Distinct().Count(), Is.EqualTo(list.Length), "no duplicates");
			Assert.That(list.Length, Is.EqualTo(Pairs.Sum(p => p.Length)));
		}

		[Test]
		public void NoPackSetsAScalarOnASharedTrait()
		{
			// A pack may add dictionary rows (they union); a scalar or list line at trait-key level is last-writer-wins across packs.
			var root = Path.Combine(AppContext.BaseDirectory, "source", "packs");
			Assert.That(Directory.Exists(root), Is.True);
			var files = Directory.GetFiles(root, "ai.yaml", SearchOption.AllDirectories);
			Assert.That(files.Length, Is.GreaterThan(20));
			// TEMPORARY until PROD-TRANSFER-ARM-MOVE-01 (Orchestrator ruling 12-19): PROD-TRANSFER-01 (f7d40fdab) arms `ProdTransfer: true` as a scalar in the pack ai.yaml files. Every pack writes the same value, so
			// last-writer-wins cannot differ; this exact line is allowed and nothing else is. The follow-up row moves the arming into the generic blocks of mods/cameo/ai/ai.yaml and deletes this allowance.
			var scalar = new Regex(@"^\t\t(?!ProdTransfer: true[ \t]*\r?$)[A-Za-z][A-Za-z0-9_]*: *[^ #\r\n]", RegexOptions.Multiline);
			// GENERALS (PR 800, reviewed 2026-12-24): a pack may bring its own bot modules (GeneralsSkillSetBotModule, @generals instances) with their scalars. A trait key that no other pack,
			// ai.yaml or player.yaml names has one writer, so nothing can be lost; a scalar on a key with a second writer still fails here.
			var traitKey = new Regex(@"^\t(?<key>[A-Za-z][A-Za-z0-9_]*(?:@[^:\s]+)?):", RegexOptions.Multiline);
			var shared = files.Select(f => File.ReadAllText(f)).Append(Source("packaging/ai.yaml")).Append(Source("packaging/player.yaml"))
				.SelectMany(t => traitKey.Matches(t).Select(m => m.Groups["key"].Value).Distinct())
				.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
			Assert.That(shared, Does.Contain("BaseBuilderBotModuleCA@generic"), "the key of the Ixian stall is a shared one");

			// The one reviewed override of a shared key: the Generals pack hands its bots from the shared MCV manager to its own (PR800_BOT_FIX: one owner). The base line it replaces is pinned with it.
			const string McvHandOver = "\n\tMcvExpansionManagerBotModule:\n\t\tRequiresCondition: (genericbot || classicbot) && !generalsbot\n";
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\n\tMcvExpansionManagerBotModule:\n\t\tSkipUnreachableDeployCellsCondition: genericbot\n\t\tRequiresCondition: genericbot || classicbot\n"));
			foreach (var file in files)
			{
				var text = File.ReadAllText(file).Replace("\r\n", "\n").Replace(McvHandOver, "\n\tMcvExpansionManagerBotModule:\n"); // the key stays, so any further scalar under it still fails
				foreach (Match m in scalar.Matches(text))
				{
					var owner = traitKey.Matches(text[..m.Index]).LastOrDefault()?.Groups["key"].Value;
					Assert.That(owner != null && !shared.Contains(owner), Is.True, file + ": " + owner + ": " + m.Value.Trim());
				}
			}
		}

		[Test]
		public void TheClassicBaseBuilderIsUntouched()
		{
			var classic = Player().Single(n => n.Key == "BaseBuilderBotModuleCA@classic").Value.Nodes;
			Assert.That(classic.Any(n => n.Key == "TechChainTypes"), Is.False, "classic keeps no tech chain, as before");
			Assert.That(classic.Single(n => n.Key == "ConstructionYardTypes").Value.Value, Is.EqualTo("zerg_lair, zerg_hive"));
		}

		[Test]
		public void EveryGenericbotSquadPersonalityKnowsEveryFactionsYard()
		{
			var player = Player();
			var full = List(player.Single(n => n.Key == "SquadManagerBotModuleCA@classic").Value.Nodes, "ConstructionYardTypes");
			Assert.That(full, Does.Contain("td_gdi_constructionyard"));
			Assert.That(full, Does.Contain("ixian_constructionyard"));
			foreach (var key in new[] { "rush", "turtle", "tech", "expansion", "steamroller", "guerrilla" })
			{
				var yards = List(player.Single(n => n.Key == "SquadManagerBotModuleCA@" + key).Value.Nodes, "ConstructionYardTypes");
				Assert.That(yards, Is.EqualTo(full), key);
			}
		}
	}
}
