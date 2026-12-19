#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Traits;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class TargetPrioPursuitTest
	{
		[Test]
		public void LostOrReplannedTargetKeepsStateAttackMoveUnlessGuardRefused()
		{
			var here = new WPos(100, 100, 0);
			var advance = Target.FromPos(new WPos(1000, 1000, 0));
			Assert.That(StateBaseCA.PursuitRelease(false, here, advance).CenterPosition, Is.EqualTo(advance.CenterPosition));
			Assert.That(StateBaseCA.PursuitRelease(true, here, advance).CenterPosition, Is.EqualTo(here));
		}

		[Test]
		public void UnknownReturnAmbushOrStaleRouteCannotAuthorizePursuit()
		{
			var proof = new PursuitEvidence(80, true, true, false, false);
			Assert.That(proof.Safe(80), Is.True);
			Assert.That(proof.Safe(81), Is.False);
			Assert.That((proof with { StaticThreat = true }).Safe(80), Is.False);
			Assert.That((proof with { MobileThreat = true }).Safe(80), Is.False);
			Assert.That((proof with { ReturnSafe = false }).Safe(80), Is.False);
			Assert.That((proof with { Complete = false }).Safe(80), Is.False);
			Assert.That(default(PursuitEvidence).Safe(0), Is.False);
		}

		[Test]
		public void OriginatingHorizonAndSuccessiveSightingsAreRequiredEvenAtOneHp()
		{
			var visit = new CyclingVisit();
			foreach (var tick in new[] { 10, 40 })
			{
				visit.Start();
				visit.Observe(1, new WPos(10 * tick, 0, 0), default, tick, 1);
				visit.FinishObservations(tick, 350);
				Assert.That(visit.Fresh(1, 30), Is.EqualTo(tick == 40));
			}

			Assert.That(visit.Fresh(1, 29), Is.False);
			Assert.That(CyclingVisit.ClosingTicks(100, 10, visit.Speed(1)), Is.EqualTo(int.MaxValue));
			visit.Start();
			visit.FinishObservations(50, 350);
			visit.Start();
			visit.Observe(1, default, default, 60, 1);
			visit.FinishObservations(60, 350);
			Assert.That(visit.Fresh(1, 30), Is.False);
		}
	}
}
