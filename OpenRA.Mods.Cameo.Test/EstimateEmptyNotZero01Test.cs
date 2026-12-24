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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ESTIMATE_EMPTY_NOT_ZERO_01: while the team memory board serves an enemy, the own walk of the fog memory feeds the estimate nothing. In the build 4 games
	// the frame was still published, so every reader saw an enemy army of 0 beside a remembered value of up to 7,639. A pass is published only when it wrote every living enemy.
	[TestFixture]
	public class EstimateEmptyNotZero01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static EnemyEstimateFrame Pass(int slots)
		{
			var frame = new EnemyEstimateFrame(slots, 0);
			frame.Begin(100, new CPos(0, 0), 1000);
			return frame;
		}

		[Test]
		public void APassThatWroteNoLivingEnemyIsNotComplete()
		{
			var frame = Pass(3);
			frame.ExpectEnemy(1);
			Assert.That(frame.Total, Is.EqualTo(0));
			Assert.That(frame.Complete(), Is.False, "the team board served the enemy: 0 is a missing value, not an army of 0");
		}

		[Test]
		public void TheOwnWalkIsUnchanged()
		{
			var frame = Pass(3);
			frame.ExpectEnemy(1);
			frame.SetEnemy(1, 7380, 0, 0, 0, 90, false, CPos.Zero);
			Assert.That(frame.Complete(), Is.True);
			Assert.That(frame.Total, Is.EqualTo(7380));

			// An enemy that was walked and really shows no army is written as 0: that is a measured 0 and it is published.
			frame.Begin(200, new CPos(0, 0), 1000);
			frame.ExpectEnemy(1);
			frame.SetEnemy(1, 0, 0, 0, 0, -1, false, CPos.Zero);
			Assert.That(frame.Complete(), Is.True);
			Assert.That(frame.Total, Is.EqualTo(0));
		}

		[Test]
		public void OneMissingEnemyAmongSeveralIsEnough()
		{
			var frame = Pass(4);
			frame.ExpectEnemy(1);
			frame.ExpectEnemy(2);
			frame.SetEnemy(1, 5000, 0, 0, 0, 90, false, CPos.Zero);
			Assert.That(frame.Complete(), Is.False, "enemy 2 would read 0 and the total would be too small");
			frame.SetEnemy(2, 1748, 0, 0, 0, 90, false, CPos.Zero);
			Assert.That(frame.Complete(), Is.True);
			Assert.That(frame.Total, Is.EqualTo(6748));
		}

		[Test]
		public void ADefeatedEnemyIsNotExpectedAndStillReadsZero()
		{
			var frame = Pass(3);
			frame.ExpectEnemy(1);
			frame.SetEnemy(1, 5000, 0, 0, 0, 90, false, CPos.Zero);
			Assert.That(frame.Complete(), Is.True, "slot 2 is defeated: the host does not expect it");
			Assert.That(frame.Army(2), Is.EqualTo(0));

			// Every enemy defeated: complete, and the total is a real 0.
			frame.Begin(200, new CPos(0, 0), 1000);
			Assert.That(frame.Complete(), Is.True);
			Assert.That(frame.Total, Is.EqualTo(0));
		}

		[Test]
		public void ANewPassForgetsTheOldExpectationsAndASlotOutsideIsIgnored()
		{
			var frame = Pass(2);
			frame.ExpectEnemy(1);
			frame.Begin(200, new CPos(0, 0), 1000);
			frame.ExpectEnemy(-1);
			frame.ExpectEnemy(2);
			Assert.That(frame.Complete(), Is.True);
		}

		[Test]
		public void TheHostExpectsEveryLivingEnemyAndWritesOnlyWalkedOnes()
		{
			var seam = Source("mods/Cameo/Traits/BotModules/BotFogMemory.EstimateSeam.cs");
			Assert.That(seam, Does.Contain("if (estimatePassOpen && enemy.WinState != WinState.Lost)\n\t\t\t\testimateBack.ExpectEnemy(EstimateSlot(enemy));"));
			Assert.That(seam, Does.Contain("if (!state.Walked)\n\t\t\t\treturn;\n\n\t\t\tstate.Walked = false;"), "numbers of an older walk are not published as the estimate of now");
			Assert.That(seam, Does.Contain("estimatePublished = estimateFront.Complete();"));
			Assert.That(seam, Does.Not.Contain("estimatePublished = true;"));

			// Expected first, before the early return for an enemy without a state: that return is exactly the case of a served enemy.
			var host = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs");
			Assert.That(host, Does.Contain("EstimateExpect(enemy);\n\t\t\tif (!EstimateOn || !estimates.TryGetValue(enemy, out var state))\n\t\t\t\treturn;"));
			Assert.That(Regex.Matches(host, @"state\.Walked = true;").Count, Is.EqualTo(1), "the one pass start marks it: the own walk and the team feed both begin there");

			// The board returns before the own walk starts; a served enemy is fed and marked by the team feed instead (ESTIMATE_FROM_TEAM_01, EstimateFromTeam01Test).
			var memory = Source("mods/Cameo/Traits/BotModules/BotFogMemory.cs");
			var served = memory.IndexOf("if (TeamMemoryOn && ObserveByTeam(enemy, out var teamHarvesters))\n\t\t\t\treturn teamHarvesters;", StringComparison.Ordinal);
			Assert.That(served, Is.GreaterThan(0).And.LessThan(memory.IndexOf("var estimate = EstimatePassBegin(enemy);", StringComparison.Ordinal)));
		}

		[Test]
		public void TheReaderFallsBackToItsOwnMemoryValue()
		{
			Assert.That(UnitBuilderBotModuleCA.SelectOutmatch(true, 7380, null), Is.EqualTo((7380L, false)), "not armed: the remembered value counts");
			Assert.That(UnitBuilderBotModuleCA.SelectOutmatch(true, 7380, 0), Is.EqualTo((0L, true)), "armed: a measured 0 counts");

			var reader = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.Outmatch01.cs");
			Assert.That(reader, Does.Contain("if (candidate.Armed && candidate.Current != null)"));
			Assert.That(reader, Does.Contain("var estimate = provider?.EnemyArmyTotal;"));
		}
	}
}
