#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UBA-ARM-01 (USER 12-09: finish the single-owner rollout): the squad lease door (UBA-SQUAD-01 S3) and the lease lifecycle
	/// (UBA-CORE-02) are armed in the generic yaml. Both stay off in code and keep their own ablation row; classic is not armed.
	/// </summary>
	[TestFixture]
	public sealed class UbaArm01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheSquadLeaseDoorIsArmedOnTheSixPersonalityBlocksAndOffInCode()
		{
			Assert.That(AblationIds.SquadLeaseMembership, Is.EqualTo("squad_lease_membership"));
			Assert.That(Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs"), Does.Contain("public readonly bool SquadLeaseMembership = false;"));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("\t\tSquadLeaseMembership: true\n").Length - 1, Is.EqualTo(6), "rush, turtle, tech, expansion, steamroller, guerrilla");

			var classic = yaml.Substring(yaml.IndexOf("\tSquadManagerBotModuleCA@classic:", StringComparison.Ordinal));
			Assert.That(classic, Does.Not.Contain("SquadLeaseMembership"), "classic stays the baseline");
		}

		[Test]
		public void TheLeaseLifecycleIsArmedInTheRegistryBlockAndOffInCode()
		{
			Assert.That(AblationIds.LeaseLifecycle, Is.EqualTo("lease_lifecycle"));

			var yaml = Source("packaging/ai.yaml");
			var block = yaml.Substring(yaml.IndexOf("\tBotUnitLeaseRegistry:\n", StringComparison.Ordinal));
			block = block.Substring(0, block.IndexOf("\t\tRequiresCondition: genericbot\n", StringComparison.Ordinal));
			Assert.That(block, Does.Contain("\t\tLeaseGenerationTokens: true\n").And.Contain("\t\tLeaseLifecycle: true\n"));
		}
	}
}
