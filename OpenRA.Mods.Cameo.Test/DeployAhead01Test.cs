#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using Step = OpenRA.Mods.CA.Traits.BotModules.Squads.DeployAheadCA.Step;

namespace OpenRA.Mods.Cameo.Test
{
	// DEPLOY-AHEAD-01 (USER 12-22: deployable units set up before the fight starts). The rules are world-free; the wiring needs a world.
	[TestFixture]
	public sealed class DeployAhead01Test
	{
		static Step Decide(bool held = false, bool deployed = false, bool retreating = false, bool inReach = false, bool tooClose = false, bool waiting = false) =>
			DeployAheadCA.Decide(held, deployed, retreating, inReach, tooClose, waiting);

		[Test]
		public void AUnitSetsUpWhenATargetIsInReach()
		{
			Assert.That(Decide(inReach: true), Is.EqualTo(Step.Deploy));
			Assert.That(Decide(inReach: true, waiting: true), Is.EqualTo(Step.None), "not again right after it was freed or told to set up");
			Assert.That(Decide(), Is.EqualTo(Step.None));
		}

		[Test]
		public void ASetUpUnitStaysUntilTheTargetIsGone()
		{
			Assert.That(Decide(held: true, deployed: true, inReach: true), Is.EqualTo(Step.Keep));
			Assert.That(Decide(held: true, deployed: true, inReach: true, waiting: true), Is.EqualTo(Step.Keep));
			Assert.That(Decide(held: true, deployed: true), Is.EqualTo(Step.Release));
			Assert.That(Decide(held: true), Is.EqualTo(Step.Release), "ordered to set up, target already gone");
		}

		[Test]
		public void RetreatAndAnEnemyUnderTheMinimumRangeComeFirst()
		{
			Assert.That(Decide(held: true, deployed: true, retreating: true, inReach: true), Is.EqualTo(Step.Release));
			Assert.That(Decide(retreating: true, inReach: true), Is.EqualTo(Step.None));
			Assert.That(Decide(held: true, deployed: true, inReach: true, tooClose: true), Is.EqualTo(Step.Undeploy));
			Assert.That(Decide(held: true, inReach: true, tooClose: true), Is.EqualTo(Step.Release));
			Assert.That(Decide(inReach: true, tooClose: true), Is.EqualTo(Step.None));
		}

		[Test]
		public void TheSetUpDistanceIsAClampedPercentOfTheDeployedRange()
		{
			Assert.That(DeployAheadCA.Reach(5000, 100), Is.EqualTo(5000));
			Assert.That(DeployAheadCA.Reach(5000, 0), Is.EqualTo(3500));
			Assert.That(DeployAheadCA.Reach(5000, 999), Is.EqualTo(6500));
		}

		[Test]
		public void AWallPieceIsNoReasonToSetUp()
		{
			Assert.That(DeployAheadCA.IsWallPiece(lineBuildNode: true, armed: false), Is.True);
			Assert.That(DeployAheadCA.IsWallPiece(lineBuildNode: true, armed: true), Is.False, "an armed wall node is a defense");
			Assert.That(DeployAheadCA.IsWallPiece(lineBuildNode: false, armed: false), Is.False);
		}

		[Test]
		public void OnlyAdvanceOrdersCountAsAdvancing()
		{
			Assert.That(DeployAheadCA.Advances("AttackMove"), Is.True);
			Assert.That(DeployAheadCA.Advances("AssaultMove"), Is.True);
			Assert.That(DeployAheadCA.Advances("Scatter"), Is.True);
			Assert.That(DeployAheadCA.Advances("Move"), Is.False, "a pull-back must reach the unit");
			Assert.That(DeployAheadCA.Advances("Attack"), Is.False);
			Assert.That(AblationIds.DeployAhead01, Is.EqualTo("deploy_ahead_01"));
		}
	}
}
