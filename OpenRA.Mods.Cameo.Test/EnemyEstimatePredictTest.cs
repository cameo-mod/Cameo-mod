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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT_ARMY_ESTIMATE E1-d (FOG-PREDICT, PT1218 finding 2): the loss predictor's foe side is scaled to the estimated army. Off in code and not armed in ai.yaml.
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

		static string RepoFile(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative)).Replace("\r\n", "\n");

		[Test]
		public void SquareLawScalesTheForeSideByTheSquareOfTheUnseenShare()
		{
			Assert.That(SquadManagerBotModuleCA.ScaleForUnseen(2.0, 4, 16), Is.EqualTo(0.125).Within(1e-12), "k = 4, k squared = 16");
			Assert.That(SquadManagerBotModuleCA.ScaleForUnseen(2.0, 2, 38), Is.EqualTo(2.0 / 361).Within(1e-12), "two units in view, 38 in the estimate: k = 19");
		}

		[Test]
		public void NothingIsScaledWhenTheEstimateDoesNotExceedWhatIsInView()
		{
			Assert.That(SquadManagerBotModuleCA.ScaleForUnseen(2.0, 38, 38), Is.EqualTo(2.0));
			Assert.That(SquadManagerBotModuleCA.ScaleForUnseen(2.0, 40, 38), Is.EqualTo(2.0));
			Assert.That(SquadManagerBotModuleCA.ScaleForUnseen(2.0, 0, 38), Is.EqualTo(2.0), "no army in view: the visible-only value stands");
		}

		[Test]
		public void TheSwitchIsOffInCodeAndNotArmedInYaml()
		{
			Assert.That(RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCAInfo.EnemyEstimatePredict.cs"), Does.Contain("public readonly bool EnemyEstimatePredict = false;"));
			Assert.That(RepoFile("mods/cameo/ai/ai.yaml"), Does.Not.Contain("EnemyEstimatePredict: true"), "armed only after the USER gate, in its own commit");
		}

		[Test]
		public void ThePredictorReadsTheEstimateOnlyThroughTheSwitchAndTheSeam()
		{
			var src = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");

			Assert.That(src, Does.Contain("return Info.EnemyEstimatePredict ? FogAdjustedRatio(ratio, enemyList) : ratio;"));
			Assert.That(src, Does.Contain("var frame = EnemyEstimateSeam?.Current;"));
			Assert.That(src, Does.Contain("return ScaleForUnseen(ratio, seen, frame.Total);"));
		}

		[Test]
		public void TheSwitchRowAndItsGroupAreRegistered()
		{
			var switches = RepoFile("tools/ai/increment_switches.yaml");

			Assert.That(switches, Does.Contain("\n  enemy_estimate_predict: capability"), "the effect class");
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      EnemyEstimatePredict: true\n"), "the spec row");
		}
	}
}
