#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// SCOUT-FOG-FIX-01: a scout-loss mark must not leak the attacker's region or value while the attacker is in fog.
	[TestFixture]
	public sealed class ScoutFogGuardTest
	{
		static string Source(string relative) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules", relative)).Replace("\r\n", "\n");

		static string Between(string text, string start, string end)
		{
			var from = text.IndexOf(start, StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThanOrEqualTo(0), start);
			var to = text.IndexOf(end, from, StringComparison.Ordinal);
			Assert.That(to, Is.GreaterThan(from), end);
			return text.Substring(from, to - from);
		}

		[Test]
		public void TheSwitchIsOffInCodeAndTheAblationRowIsRegistered()
		{
			var scout = Source("ScoutBotModule.cs");
			Assert.That(scout, Does.Contain("public readonly bool ScoutFogGuardEnabled = false;"));
			Assert.That(scout, Does.Contain("bool ScoutFogGuardOn => Info.ScoutFogGuardEnabled && !ablateScoutFogGuard.Off(player, AblationIds.ScoutFogGuard);"));
			Assert.That(AblationSpecIds(), Does.Contain("scout_fog_guard"));
		}

		[Test]
		public void AnAttackerInFogLeavesNoAttackerRegionOrValueInTheMarks()
		{
			var scout = Source("ScoutBotModule.cs");
			Assert.That(scout, Does.Contain("if (ScoutFogGuardOn && !e.Attacker.CanBeViewedByPlayer(player))"), "the fog branch is gated on the attacker being out of view");
			var fogBranch = Between(scout, "if (self.OccupiesSpace == null)", "// ENGLOG-NRE-FIX");
			Assert.That(fogBranch, Does.Not.Contain("e.Attacker"), "the fog branch must not read the attacker's location or cost");
			Assert.That(fogBranch, Does.Contain("regions.IndexOf(self.Location)"), "the fog branch marks the scout's own location");
			Assert.That(fogBranch, Does.Contain("self.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost"), "the fog branch marks the scout's own loss");
		}

		[Test]
		public void TheVisibleAttackerPathIsTheOriginalMark()
		{
			var scout = Source("ScoutBotModule.cs");
			Assert.That(scout, Does.Contain("var value = e.Attacker.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;"));
			Assert.That(scout, Does.Contain("var index = regions.IndexOf(e.Attacker.Location);"));
			Assert.That(scout, Does.Contain("dangerByRegion[index] = (existing.Value + Math.Max(1, value), world.WorldTick);"));
		}

		static IReadOnlyCollection<string> AblationSpecIds() => OpenRA.Mods.Cameo.Dev.AblationSpec.RegistryIds();
	}
}
