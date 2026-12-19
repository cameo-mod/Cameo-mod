#region Copyright & License Information
/*
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class AttackOpeningsShadowTest
	{
		static string Source()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			return File.ReadAllText(Path.Combine(dir.FullName, "OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs")).Replace("\r\n", "\n");
		}

		[Test]
		public void ReleaseGateHasTheOriginalInputsAndVerdict()
		{
			var src = Source();
			var start = src.IndexOf("internal bool PassesRiskGate(CPos cell, int attackerValue)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			var end = src.IndexOf("public static bool PassesRiskGate(int attackerValue", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start));
			var gate = src[start..end];
			var release = Regex.Replace(gate, @"#if CAMEO_DEV_LOGGING\n.*?#endif\n", "", RegexOptions.Singleline);
			Assert.That(release, Does.Not.Contain("attackOpeningsShadow"));
			Assert.That(release, Does.Not.Contain("Stopwatch"));
			Assert.That(release, Does.Contain("var threat = threatProviders.MergedThreatAt(cell);\n\t\t\tvar pass = PassesRiskGate(attackerValue, threat, Info.AttackRiskMargin);"));
			Assert.That(release, Does.Contain("return pass;"));
		}

		[Test]
		public void ShadowReportsUnavailableInputsWithoutInventingAQuote()
		{
			var src = Source();
			Assert.That(src, Does.Contain(".Str(\"predicted_loss\", \"unavailable\")"));
			Assert.That(src, Does.Contain(".Str(\"route_exposure\", \"unavailable\")"));
			Assert.That(src, Does.Contain(".Str(\"order_provenance\", \"unavailable\")"));
			Assert.That(src, Does.Contain("BotOrderSource.TryKey("));
			Assert.That(src, Does.Contain(".Long(\"sample_elapsed_stopwatch_ticks\", elapsed)"));
			Assert.That(src, Does.Contain(".Str(\"observation_scope\", \"first_reporting_provider\")"));
			Assert.That(src, Does.Contain(".Long(\"status_samples\", attackOpeningsClear + attackOpeningsThreat + attackOpeningsStale + attackOpeningsUnavailable)"));
			Assert.That(src, Does.Contain("attackOpeningsShadowNextTick = (long)World.WorldTick + 75;"));
		}
	}
}
