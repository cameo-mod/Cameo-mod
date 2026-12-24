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
	public sealed class AaNeedSeen01Test
	{
		const int Sam = 700;
		const int Gain = 25;
		const int Need = 2;

		[Test]
		public void FiveSpeculativeAsksOnlyPlaceOneSite()
		{
			Assert.That(AaNeedSeenCA.Allows(true, false, false, 0, 0, 0, Sam, Gain, Need, out _), Is.True);
			Assert.That(AaNeedSeenCA.Allows(true, false, false, 0, 1, Sam, Sam, Gain, Need, out _), Is.False);
			for (var i = 0; i < 3; i++)
				Assert.That(AaNeedSeenCA.Allows(true, true, false, 0, 0, 0, Sam, Gain, Need, out _), Is.False);
		}

		[Test]
		public void CancelledReservationLeavesTheReceiptUnused()
		{
			Assert.That(AaNeedSeenCA.Allows(true, false, false, 0, 1, Sam, Sam, Gain, Need, out _), Is.False);
			Assert.That(AaNeedSeenCA.Allows(true, false, false, 0, 0, 0, Sam, Gain, Need, out _), Is.True);
		}

		[Test]
		public void SeenAircraftReopensAfterLossAndScalesAcrossTypes()
		{
			Assert.That(AaNeedSeenCA.Allows(false, true, true, 1, 0, 0, Sam, Gain, Need, out var floor), Is.True);
			Assert.That(floor, Is.EqualTo(Sam));
			Assert.That(AaNeedSeenCA.Allows(false, true, true, 5600, 1, Sam, Sam, Gain, Need, out var cap), Is.True);
			Assert.That(cap, Is.EqualTo(1400));
			Assert.That(AaNeedSeenCA.Allows(false, true, true, 5600, 1, Sam, Sam + 1, Gain, 1, out _), Is.False);
			Assert.That(AaNeedSeenCA.Allows(true, false, true, 0, 0, 0, Sam, Gain, Need, out _), Is.False);
		}

		[TestCase(0, false)]
		[TestCase(500, false)]
		[TestCase(700, true)]
		[TestCase(4500, true)]
		public void LearnedMinimumNeedsEnoughObservedAirForTheAskingPrice(int air, bool secondAllowed)
		{
			Assert.That(AaNeedSeenCA.Allows(true, false, false, air, 0, 0, Sam, Gain, Need, out var cap), Is.True);
			Assert.That(cap, Is.EqualTo(secondAllowed ? 2 * Sam : Sam));
			Assert.That(AaNeedSeenCA.Allows(true, true, air > 0, air, 1, Sam, Sam, Gain, Need, out _), Is.EqualTo(secondAllowed));
			Assert.That(AaNeedSeenCA.Allows(true, true, air > 0, air, 2, 2 * Sam, Sam, Gain, Need, out _), Is.False);
		}

		[Test]
		public void CargoAndCarrierEachAgeFromTheirOwnEvidence()
		{
			Assert.That(AaNeedSeenCA.CargoValue(600, 0, 100, 100, 200), Is.EqualTo(300));
			Assert.That(AaNeedSeenCA.CargoValue(600, 100, 0, 100, 200), Is.EqualTo(300));
			Assert.That(AaNeedSeenCA.CargoValue(600, 0, 200, 200, 200), Is.Zero);
		}

		[Test]
		public void BlindAndExpiredEvidenceHaveNoValue()
		{
			Assert.That(AaNeedSeenCA.Allows(false, false, false, 0, 0, 0, Sam, Gain, Need, out _), Is.False);
			Assert.That(AaNeedSeenCA.Fade(800, 15000, 30000), Is.EqualTo(400));
			Assert.That(AaNeedSeenCA.Fade(800, 30000, 30000), Is.Zero);
		}
	}
}
