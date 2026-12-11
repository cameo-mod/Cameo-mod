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
using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// LAG-RCA-02: the first TARGET-PRIO plan of a game paid the effective model's lazy corpus scans, weapon models and unit
	/// profiles inside a bot tick (12-09 playtests: 2,194 ms and 1,824 ms, each in the window of that game's first tp_plan).
	/// The fix builds them at load; these tests pin that the warm-up memoises and changes no value.
	/// </summary>
	[TestFixture]
	public sealed class LagRca02Test
	{
		static string RepoRoot()
		{
			foreach (var start in new[] { AppDomain.CurrentDomain.BaseDirectory, TestContext.CurrentContext.TestDirectory })
			{
				if (string.IsNullOrEmpty(start))
					continue;

				var dir = new DirectoryInfo(start);
				for (var i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
					if (File.Exists(Path.Combine(dir.FullName, "mods", "cameo", "mod.yaml")))
						return dir.FullName;
			}

			Assert.Ignore("repo root with mods/cameo/mod.yaml not found");
			return null;
		}

		static (BotWeaponModelTable Table, string[] Weapons) Fresh()
		{
			var manifest = MiniYamlMirror.LoadManifest(RepoRoot());
			var rs = MiniYamlMirrorRuleset.FromManifest(manifest);
			var weapons = rs.Weapons.Keys.Where(k => !k.StartsWith('^')).Take(40).ToArray();
			return (BotWeaponModelTable.FromFiles(manifest.Weapons, manifest.Rules, BotCensusFileTest.LoadCommitted()), weapons);
		}

		[Test]
		public void WarmUpModelsEachWeaponOnceAndThenOnlyReads()
		{
			var (table, weapons) = Fresh();
			ClassicAssert.AreEqual(weapons.Length, table.WarmUp(weapons));
			ClassicAssert.AreEqual(0, table.WarmUp(weapons), "the second warm-up finds every weapon memoised");

			var before = weapons.Select(table.Compute).ToArray();
			for (var i = 0; i < weapons.Length; i++)
				ClassicAssert.AreSame(before[i], table.Compute(weapons[i]), "Compute after the warm-up is a cache read");
		}

		[Test]
		public void WarmUpChangesNoModelledValue()
		{
			var (cold, weapons) = Fresh();
			var (warm, _) = Fresh();
			warm.WarmUp(weapons);

			foreach (var w in weapons)
			{
				var a = cold.Compute(w);
				var b = warm.Compute(w);
				ClassicAssert.AreEqual(a?.IsModelled, b?.IsModelled, w);
				foreach (var armor in cold.Target.ArmorCensus.Keys)
					ClassicAssert.AreEqual(a?.NominalPerShotAgainst(armor), b?.NominalPerShotAgainst(armor), w + " vs " + armor);
			}

			ClassicAssert.AreEqual(cold.Target.MedianWeaponRange, warm.Target.MedianWeaponRange);
		}

		[Test]
		public void UnavailableTableWarmsNothing()
		{
			ClassicAssert.AreEqual(0, BotWeaponModelTable.Unavailable.WarmUp(new[] { "M1Carbine" }));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheModelsAreWarmedAtLoadNotOnTheFirstPlan()
		{
			var created = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			var start = created.IndexOf("protected override void Created(Actor self)", StringComparison.Ordinal);
			var end = created.IndexOf("protected override void TraitEnabled(Actor self)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			StringAssert.Contains("TargetPrioWarmModels();", created.Substring(start, end - start), "Created runs at world load for every module instance, enabled or not");

			var tp = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TargetPrio.cs");
			StringAssert.Contains("table.WarmUp(weapons);", tp);
			StringAssert.Contains("BotUnitProfiles.Get(rules, info, true);", tp);
			StringAssert.Contains("if (TpModelsWarmed.TryGetValue(rules, out _))", tp, "once per ruleset, shared by every bot");
			StringAssert.Contains("if (!Player.IsBot)\n\t\t\t\treturn;", tp, "Fable N2: only a bot player's world pays the warm-up (no shell map, editor or human seat)");

			var table = Source("mods/CA/Traits/BotModules/BotModuleLogic/BotWeaponModelTable.cs");
			StringAssert.Contains("try\n\t\t\t{\n\t\t\t\tTarget.WarmUp();\n\t\t\t}\n\t\t\tcatch (Exception e)", table, "Fable N1: a throwing corpus scan never stops the load");

			var target = Source("mods/CA/Traits/BotModules/BotModuleLogic/BotTargetModel.cs");
			// S3: the census members read the file; the ruleset scan is compiled and forced in DEV only.
			StringAssert.Contains("public IReadOnlyDictionary<string, int> ArmorCensus => census.ArmorCensus;", target);
			StringAssert.Contains("public double MedianWeaponRange => census.MedianWeaponRange;", target);
			StringAssert.Contains("#if CAMEO_DEV_LOGGING\n\t\t\t_ = scanLazy.Value;", target, "the scan is DEV-only");
			StringAssert.Contains("\t\t\t_ = medianWeaponRangeLazy.Value;\n#endif", target, "the scan is DEV-only");
		}
	}
}
