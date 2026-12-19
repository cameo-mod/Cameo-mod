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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT_ARMY_ESTIMATE E1-d (FOG-PREDICT, PT1218 finding 2; Fable F1-F6, R1, R2, N1, N2): the loss predictor prices the foe side at the enemy strength AT THE
	// PLACE of the visible foes (BotFightQuote.EnemyAt through FightQuoteAt, at their centre), scaled on the uncapped ratio. A restraint: the ratio only falls.
	// Armed in the six generic blocks of ai.yaml; the ablation enemy_estimate_predict is the off-path.
	[TestFixture]
	public sealed class EnemyEstimatePredictTest
	{
		static string RepoRoot()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return dir.FullName;
		}

		// The YAML and Python switch files are not linked into the test project; the .cs files are read through the linked source tree.
		static string RepoFile(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative)).Replace("\r\n", "\n");

		static string Source(string file) => RepoFile(file); // the callers pass repository-relative paths (OpenRA.Mods.CA/...), which the linked source/ copy does not use

		static int Count(string text, string needle) => Regex.Matches(text, Regex.Escape(needle)).Count;

		const string PredictorPath = "OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs";
		const string PredictorCorePath = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BotCombatPredictor.cs";

		[Test]
		public void SquareLawScalesTheRatioByTheSquareOfThePlaceOverTheSeen()
		{
			Assert.That(BotFightQuote.ScaleAtPlace(2.0, 4, 16), Is.EqualTo(0.125).Within(1e-12), "k = 4, k squared = 16");
			Assert.That(BotFightQuote.ScaleAtPlace(2.0, 2, 38), Is.EqualTo(2.0 / 361).Within(1e-12), "k = 19");
		}

		[Test]
		public void NothingIsScaledWhenThePlaceDoesNotExceedWhatIsSeen()
		{
			Assert.That(BotFightQuote.ScaleAtPlace(2.0, 38, 38), Is.EqualTo(2.0));
			Assert.That(BotFightQuote.ScaleAtPlace(2.0, 40, 38), Is.EqualTo(2.0));
			Assert.That(BotFightQuote.ScaleAtPlace(2.0, 0, 38), Is.EqualTo(2.0), "nothing seen: the visible-only value stands");
		}

		// Fable F1: one scout with a large whole-map estimate far away must not predict a loss. The place strength counts only the local unlocated share.
		[Test]
		public void ALoneScoutWithAFarEstimateDoesNotPredictALoss()
		{
			var atPlace = BotFightQuote.EnemyAt(seenMobile: 100, rememberedMobile: 0, seenStatic: 0, rememberedStatic: 0, unlocated: 0, unlocatedPermille: 500);
			Assert.That(atPlace, Is.EqualTo(100), "the place holds the scout and nothing else");
			Assert.That(BotFightQuote.ScaleAtPlace(2.0, 100, atPlace), Is.EqualTo(2.0), "the ratio is unchanged: no retreat from one scout");
		}

		[Test]
		public void ALocalUnlocatedShareCountsAtThePlace()
		{
			var atPlace = BotFightQuote.EnemyAt(seenMobile: 100, rememberedMobile: 0, seenStatic: 0, rememberedStatic: 0, unlocated: 1000, unlocatedPermille: 500);
			Assert.That(atPlace, Is.EqualTo(600));
			Assert.That(BotFightQuote.ScaleAtPlace(2.0, 100, atPlace), Is.EqualTo(2.0 / 36).Within(1e-12));
		}

		// Fable R1: the scale must act on the uncapped ratio. A 30,000 army against one scout (100) with the place quoted at 1,350 is a clear win: the capped
		// value (100) divided by 13.5 squared reads a loss, so the cap must come after the scale.
		[Test]
		public void TheCapComesAfterTheScaleSoABigWinStaysAWin()
		{
			Assert.That(BotFightQuote.ScaleAtPlace(BotCombatPredictor.MaxRatio, 100, 1350), Is.LessThan(1), "the wrong order: the capped value reads a loss");
			Assert.That(Math.Min(BotCombatPredictor.MaxRatio, BotFightQuote.ScaleAtPlace(1e6, 100, 1350)), Is.GreaterThan(1), "the right order: the uncapped ratio scaled, then capped");
		}

		[Test]
		public void TheReaderPricesThePlaceOnTheUncappedRatioAndNotTheWholeMapEstimate()
		{
			var src = Source(PredictorPath);

			Assert.That(src, Does.Contain("return Math.Min(BotCombatPredictor.MaxRatio, BotFightQuote.ScaleAtPlace(uncapped, seen, atPlace));"));
			Assert.That(src, Does.Contain("var centre = new WPos((int)(sumX / count), (int)(sumY / count), (int)(sumZ / count));"), "R2: the place is the centre of the visible foes");
			Assert.That(src, Does.Contain("atPlace = FightQuoteAt(centre, seenMobile, seenStatic);"));
			Assert.That(src, Does.Not.Contain("FightQuoteAt(squad.CenterPosition"), "R2: not where the squad stands");
			Assert.That(src, Does.Contain("if (SeenIsDefence(e))\n\t\t\t\t\tseenStatic += value;"), "F5: armed buildings are the seen static side");
			Assert.That(src, Does.Not.Contain("frame.Total"), "no whole-map total reaches the ratio");
			Assert.That(src, Does.Not.Contain("EnemyEstimateSeam"), "the reader does not go through the frame");
			Assert.That(src, Does.Contain("var uncapped = BotCombatPredictor.UncappedRatio(own, foes, eff);"));
			Assert.That(src, Does.Contain("return EnemyEstimatePredictOn ? FogAdjustedRatio(uncapped, ratio, squad, enemyList) : ratio;"));
		}

		[Test]
		public void TheUncappedRatioIsASiblingOfPredictWithTheSameZeroCases()
		{
			var core = Source(PredictorCorePath);

			Assert.That(core, Does.Contain("public static double UncappedRatio("), "R1: the uncapped value the scale needs");
			Assert.That(core, Does.Contain("if (ownStrength <= 0 && enemyStrength <= 0)\n\t\t\t\treturn 1;"));
			Assert.That(core, Does.Contain("if (enemyStrength <= 0)\n\t\t\t\treturn double.PositiveInfinity;"));
			Assert.That(core, Does.Contain("if (ownStrength <= 0)\n\t\t\t\treturn 0;"));
		}

		[Test]
		public void TheRowIsAnAblatableFlagWithADevOnlyLogThatNamesItsInputs()
		{
			var src = Source(PredictorPath);

			Assert.That(src, Does.Contain("AblationLatch ablateEnemyEstimatePredict;"));
			Assert.That(src, Does.Contain("internal bool EnemyEstimatePredictOn => Info.EnemyEstimatePredict && !ablateEnemyEstimatePredict.Off(Player, AblationIds.EnemyEstimatePredict);"));
			Assert.That(src, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tEnemyEstimatePredictRow(squad, uncapped, ratio, enemyList);\n#endif\n\t\t\treturn EnemyEstimatePredictOn"), "the DEV row is written before the returned value");
			Assert.That(src, Does.Contain("if ((++enemyEstimateRowsSeen & 63) != 0 || enemyEstimateRowsWritten >= 2000)"), "one row in 64, at most 2000 a game");
			Assert.That(src, Does.Contain("Log.Write(\"debug\", $\"ESTIMATE-PREDICT tick="), "the row text");
			Assert.That(src, Does.Contain("seat={Array.IndexOf(World.Players, Player)}"), "N2: the seat");
			Assert.That(src, Does.Contain("place={atPlace} own={own}"), "N2: the place and the own value");
			Assert.That(src, Does.Contain("us={us}"), "N2: the reader's microseconds");
		}

		[Test]
		public void TheInfoFlagIsOffInCodeAndArmedInTheSixGenericBlocks()
		{
			Assert.That(Source("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCAInfo.EnemyEstimatePredict.cs"), Does.Contain("public readonly bool EnemyEstimatePredict = false;"));
			Assert.That(Count(RepoFile("mods/cameo/ai/ai.yaml"), "EnemyEstimatePredict: true"), Is.EqualTo(6), "six generic blocks, one arm each");
		}

		[Test]
		public void TheAblationIdIsTheSwitchRowName()
		{
			var ids = Source("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/AblationIds.EnemyEstimatePredict.cs");
			Assert.That(ids, Does.Contain("public const string EnemyEstimatePredict = \"enemy_estimate_predict\";"));
		}

		[Test]
		public void TheSwitchRowIsARestraintThatNeedsTheEstimate()
		{
			var switches = RepoFile("tools/ai/increment_switches.yaml");

			Assert.That(switches, Does.Contain("\n  enemy_estimate_predict: restraint"), "the effect class (the ratio only falls)");
			Assert.That(switches, Does.Contain("\n  enemy_estimate_predict: [enemy_estimate]"), "the needs entry: without the estimate pass the group is inert");
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      EnemyEstimatePredict: true\n  raider_ceiling:"), "the spec row, with no stray blank line (12-19 integration: raider_ceiling follows it in the union order)");
		}
	}
}
