// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ExpansionVerdictCount01Test
	{
		static string Source(string part) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
			"mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule" + part + ".cs")).Replace("\r\n", "\n");

		[Test]
		public void ObservesExistingSearchesOnly()
		{
			var reader = Source(".VerdictDev");
			Assert.That(reader, Does.Contain("#if CAMEO_DEV_LOGGING\nusing System;"));
			Assert.That(reader.TrimEnd(), Does.EndWith("#endif"));
			foreach (var forbidden in new[] { "WitnessOrProbe(", "ProbeLeg(", ".ToList(", ".ToArray(", "TryConsumeProbe(", "TryConsumeSite(", "foreach (" })
				Assert.That(reader, Does.Not.Contain(forbidden));

			var planner = Source("");
			Assert.That(planner, Does.Contain("claimDistanceMemo.Cost.Begin(world.WorldTick > 10 &&"));
			Assert.That(planner, Does.Contain("RecordLegDev(key, w, probeStart);\n#endif\n\t\t\trouteWitnesses[key] = w;"));
			Assert.That(planner.Split("RetireLegDev(").Length - 1, Is.EqualTo(3));
			Assert.That(reader, Does.Contain("plannerDetails >= 64").And.Contain("plannerRows >= 128").And.Contain("plannerRetry.Count < 4096"));
#if !CAMEO_DEV_LOGGING
			Assert.That(typeof(ExpansionPlannerBotModule).GetNestedType("OrderCostDev", System.Reflection.BindingFlags.NonPublic), Is.Null);
#endif
		}
	}
}
