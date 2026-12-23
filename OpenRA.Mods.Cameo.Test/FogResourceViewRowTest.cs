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
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// BWM step 5 slice 8a-3 (row fog_resource_view, capability; needs bwm_team_memory): the row plumbing of the fog-honest ore view. The flag is off in code and armed with the other team-memory flags;
	// the class, group and needs rows, the ablation id and the pin recount exist. The readers (8a-5) and the board join (8a-4) pin their own wiring.
	[TestFixture]
	public sealed class FogResourceViewRowTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		[Test]
		public void TheFlagIsOffInCodeTheIdExistsAndTheGenericBlocksArmItWithTheOtherTeamMemoryFlags()
		{
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotSituation.cs"), Does.Contain("public readonly bool FogResourceView01 = false;"));
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.FogResourceView.cs"), Does.Contain("FogResourceView = \"fog_resource_view\""));

			var yaml = Source("packaging/ai.yaml");
			var armed = yaml.Split("FogResourceView01: true").Length - 1;
			Assert.That(armed, Is.GreaterThan(0));
			Assert.That(armed, Is.EqualTo(yaml.Split("HarvesterTeamCounts01: true").Length - 1), "armed in exactly the blocks that arm the team memory readers");
		}

		[Test]
		public void TheRowsExistAndTheRowIsCapabilityWithItsPrerequisite()
		{
			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  fog_resource_view: [bwm_team_memory]"));
			Assert.That(switches, Does.Contain("\n  fog_resource_view: capability"));
			Assert.That(switches, Does.Contain("\n  fog_resource_view:                 #"));
			Assert.That(switches, Does.Contain("      FogResourceView01: true"));
		}
	}
}
