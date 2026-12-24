#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class AirSortieEvidenceTest
	{
		static AirSortieEvidence Start(int hp = 100)
		{
			var e = new AirSortieEvidence();
			e.Observe(1, hp, 100);
			return e;
		}

		[TestCase(70, 0, 2)]
		[TestCase(80, 30, 0)]
		public void NestedBeforeOrAfterHost(int firstPost, int credit, int unknown)
		{
			var e = Start();
			e.Hit(2, 20, firstPost, 100);
			e.Hit(2, 10, 70, 100);
			Assert.That(e.Effective, Is.Zero);
			e.Close(3);
			Assert.That(e.Effective, Is.EqualTo(credit));
			Assert.That(e.Unknown, Is.EqualTo(unknown));
		}

		[TestCase(30, 0, 0, 0)]
		[TestCase(10, 10, 20, 0)]
		[TestCase(-80, 100, 10, 90)]
		[TestCase(10, 15, -5, 15)]
		public void BoundaryOrNestedHealCensorsWholeTick(int d, int post, int next, int last)
		{
			var e = Start(20);
			e.Hit(2, d, post, 100);
			e.Hit(2, next, last, 100);
			e.Close(3);
			Assert.That(e.Unknown, Is.EqualTo(2));
			Assert.That(e.Effective, Is.Zero);
		}

		[Test]
		public void OnlyLaterObservationRestoresSnapshot()
		{
			var e = Start();
			e.Hit(2, null, 50, 100);
			e.Observe(2, 50, 100);
			e.Hit(2, 10, 40, 100);
			e.Observe(3, 40, 100);
			e.Hit(3, 0, 40, 100);
			e.Hit(3, -10, 50, 100);
			e.Hit(3, 10, 40, 100);
			e.Close(4);
			Assert.That(e.Unknown, Is.EqualTo(2));
			Assert.That(e.Effective, Is.EqualTo(10));
		}

		[Test]
		public void OverflowDoesNotHideSoleLethalOrMixVictims()
		{
			var e = Start(20);
			var other = Start();
			for (var i = 1; i <= 18; i++)
				Assert.That(e.Revise(), Is.EqualTo(i <= 16));
			Assert.That(e.Dropped, Is.EqualTo(2));
			e.Hit(2, 30, 0, 100);
			other.Hit(2, 40, 60, 100);
			other.Close(2, true);
			Assert.That(other.Unknown, Is.EqualTo(1));
			Assert.That(e.Effective, Is.Zero);
			e.Close(3);
			Assert.That(e.Effective, Is.EqualTo(20));
			Assert.That(e.Unknown, Is.Zero);
		}
	}
}
#endif
