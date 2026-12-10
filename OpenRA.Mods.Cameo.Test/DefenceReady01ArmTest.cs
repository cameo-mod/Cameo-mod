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
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// DEFENCE-READY-01 slice 1 yaml switch. WIRE-A-01 (Orchestrator ruling 2026-12-10; DEFENCE_READY_DESIGN_04_DELTA_01 R1a): the switch is OFF in ai.yaml.
	// No IBotDefenceReadiness provider exists, and a forecast hold of a READY defence is ruled out while a legal cell exists, so an armed line claimed a
	// behaviour that could not happen. Reads the copy under source/.
	[TestFixture]
	public sealed class DefenceReady01ArmTest
	{
		static string AiYaml() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging/ai.yaml")).Replace("\r\n", "\n");

		[Test]
		public void OffOnceInTheGenericbotBaseBuilderBlockAndArmedNowhere()
		{
			Assert.That(Regex.Matches(AiYaml(), @"\n\t\tDefenceReadyHold: false\n").Count, Is.EqualTo(1), "named once, off, in the genericbot base-builder block");
			Assert.That(Regex.Matches(AiYaml(), "DefenceReadyHold:").Count, Is.EqualTo(1), "no second line anywhere");
			Assert.That(AiYaml(), Does.Not.Contain("DefenceReadyHold: true"), "not armed while no provider exists");
			Assert.That(AiYaml(), Does.Contain("\t\tReadyWatchdogAll: true\n\t\tNoSpaceBan: true\n\t\tRefinerySafetyAllClaims: true\n\t\t# DEFENCE-READY-01 slice 1"));
		}
	}
}
