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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// CP13 (CHATGPT_03_VERIFY_01 section 4, Leader order 2026-11-30): three pieces of dead content were removed. A player prerequisite "brutalaiorhuman" that no rule requires,
	// the ^ZergAIProductionBoost template (its only user was a commented-out Inherits), and the commented Inherits itself. Nothing consumed any of them (git grep over the
	// whole tree, 365 .oramap archives and 399 yaml/lua members: zero hits), so there is no behaviour change. This pins that they stay gone and that no rule file names them again.
	[TestFixture]
	public sealed class DeadContentCp13Test
	{
		static readonly string[] Files =
		{
			"packaging/ai.yaml", "packaging/player.yaml", "packaging/world.yaml", "packaging/starcraft.yaml", "packaging/zerg-templates.yaml",
		};

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void NoStagedRuleFileNamesTheRemovedPrerequisiteTemplateOrModifier()
		{
			foreach (var file in Files)
			{
				var text = Source(file);
				foreach (var token in new[] { "brutalaiorhuman", "brutalorhuman", "ZergAIProductionBoost", "zergaiboostanybot" })
					Assert.That(text, Does.Not.Contain(token), file + " must not name " + token);
			}
		}

		[Test]
		public void ThePlayerNoLongerProvidesThePrerequisiteAndNoRuleRequiredIt()
		{
			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			Assert.That(player.Any(n => n.Key == "ProvidesPrerequisite@brutalorhuman"), Is.False);

			// the neighbours the removal touched are intact
			Assert.That(player.Any(n => n.Key == "ProvidesPrerequisite@demandartillery"), Is.True);
			Assert.That(player.Any(n => n.Key == "PowerDownBotModule"), Is.True);
		}

		[Test]
		public void TheZergTemplateNeighboursSurviveTheRemoval()
		{
			var starcraft = MiniYaml.FromString(Source("packaging/starcraft.yaml"), "starcraft");
			Assert.That(starcraft.Any(n => n.Key == "^ZergAIProductionBoost"), Is.False);
			Assert.That(starcraft.Any(n => n.Key == "sc_zerg_larva"), Is.True);

			var templates = MiniYaml.FromString(Source("packaging/zerg-templates.yaml"), "zerg-templates");
			var zergBase = templates.Single(n => n.Key == "^BaseBuildingZerg").Value.Nodes;
			Assert.That(zergBase.Any(n => n.Key.StartsWith("Inherits", StringComparison.Ordinal) && n.Value.Value == "^BaseBuilding"), Is.True);
			Assert.That(zergBase.Any(n => n.Key == "RequiresBuildableArea"), Is.True);
		}
	}
}
