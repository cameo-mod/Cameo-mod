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
	public sealed class CounterMix01ATest
	{
		[Test]
		public void ACounterThatScoresTwiceAsMuchForTwiceThePriceTies()
		{
			Assert.That(CounterMixCA.PerCredit(6000, 1200), Is.EqualTo(CounterMixCA.PerCredit(3000, 600)));
		}

		[Test]
		public void OutmatchedProfileIncreasesTheRelativePenalty()
		{
			var stronger = OutmatchCA.CounterStrength(200, 1000, 100);
			Assert.That(CounterMixCA.Factor(5, 10, CounterMixCA.ScaleStrength(100, 200)), Is.EqualTo(50));
			Assert.That(CounterMixCA.Factor(5, 10, CounterMixCA.ScaleStrength(100, stronger)), Is.LessThan(50));
		}

		[TestCase(0, 15)]
		[TestCase(3000, 58)]
		[TestCase(6000, 100)]
		[TestCase(9000, 100)]
		public void EvenTheFlooredFactorFadesLinearlyToNeutral(int age, int factor)
		{
			Assert.That(CounterMixCA.Fade(15, age, 6000), Is.EqualTo(factor));
		}

		[TestCase(5, 10, 100, 50)]
		[TestCase(0, 10, 100, 15)]
		[TestCase(1, 10, 200, 15)]
		[TestCase(10, 10, 200, 100)]
		[TestCase(0, 0, 200, 100)]
		[TestCase(0, 10, 0, 100)]
		public void RelativeWeightIsBounded(long grade, long best, int strength, int factor)
		{
			Assert.That(CounterMixCA.Factor(grade, best, strength), Is.EqualTo(factor));
		}
	}
}
