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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CounterMix01BTest
	{
		[Test]
		public void NewSightingDoesNotRefreshOlderActorsOfEitherType()
		{
			var sample = new CounterMixObservation(10000, 6000);
			sample.Observe(1, "tank", 1200, 10000);
			sample.Observe(2, "tank", 1200, 7000);
			sample.Observe(3, "infantry", 600, 7000);
			sample.Observe(4, "infantry", 600, 4000);
			sample.Observe(5, "old", 6000, 3000);

			Assert.That(sample.Values["tank"], Is.EqualTo(1800));
			Assert.That(sample.Values["infantry"], Is.EqualTo(300));
			Assert.That(sample.Values.ContainsKey("old"), Is.False);
			Assert.That(sample.Confidence, Is.EqualTo(218));
		}

		[Test]
		public void TwentyExpiredTanksAndOneFreshRiflemanGiveNearlyNeutralConfidence()
		{
			var sample = new CounterMixObservation(10000, 6000);
			for (uint id = 1; id <= 20; id++)
				sample.Observe(id, "tank", 1200, 3000);

			sample.Observe(21, "rifleman", 100, 10000);
			Assert.That(sample.Values.ContainsKey("tank"), Is.False);
			Assert.That(sample.Values["rifleman"], Is.EqualTo(100));
			Assert.That(sample.Confidence, Is.EqualTo(4));

			sample.ForgetVisibleDeath(1);
			Assert.That(sample.Values["rifleman"], Is.EqualTo(100));
			Assert.That(sample.Revision, Is.EqualTo(1));
		}

		[Test]
		public void AVisibleDeathRemovesOnlyItsContributionAndInvalidatesCachedScores()
		{
			var sample = new CounterMixObservation(3000, 6000);
			sample.Observe(1, "tank", 1200, 3000);
			sample.Observe(2, "tank", 1200, 0);
			sample.Observe(3, "infantry", 600, 0);

			sample.ForgetVisibleDeath(1);
			Assert.That(sample.Values["tank"], Is.EqualTo(600));
			Assert.That(sample.Values["infantry"], Is.EqualTo(300));
			Assert.That(sample.Revision, Is.EqualTo(1));
			Assert.That(sample.Confidence, Is.EqualTo(500));

			sample.ForgetVisibleDeath(1);
			Assert.That(sample.Revision, Is.EqualTo(1));
			sample.ForgetVisibleDeath(2);
			sample.ForgetVisibleDeath(3);
			Assert.That(sample.Values, Is.Empty);
			Assert.That(sample.Confidence, Is.Zero);
		}
	}
}
