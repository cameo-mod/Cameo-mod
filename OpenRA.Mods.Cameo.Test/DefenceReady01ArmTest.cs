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
	// DEFENCE-READY-01 slice 1 yaml arm (separate commit; stays on the branch until an arming GO). Reads the copy under source/.
	[TestFixture]
	public sealed class DefenceReady01ArmTest
	{
		static string AiYaml() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging/ai.yaml")).Replace("\r\n", "\n");

		[Test]
		public void ArmedOnceInTheGenericbotBaseBuilderBlock()
		{
			Assert.That(Regex.Matches(AiYaml(), @"\n\t\tDefenceReadyHold: true\n").Count, Is.EqualTo(1), "armed once, in the genericbot base-builder block");
			Assert.That(AiYaml(), Does.Contain("\t\tReadyWatchdogAll: true\n\t\tNoSpaceBan: true\n\t\tRefinerySafetyAllClaims: true\n\t\t# DEFENCE-READY-01 slice 1"));
		}
	}
}
