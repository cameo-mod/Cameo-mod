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
	public class TransportNeed01Test
	{
		[TestCase(true, true, false, true, true)]
		[TestCase(true, true, true, true, false)]
		[TestCase(true, true, false, false, false)]
		[TestCase(false, true, false, true, false)]
		[TestCase(true, false, false, true, false)]
		public void OnlyEmptyUnarmedMobileCargo(bool mobile, bool cargo, bool loaded, bool unarmed, bool expected)
		{
			Assert.That(TransportNeedCA.EmptyHull(mobile, cargo, loaded, unarmed), Is.EqualTo(expected));
		}

		[Test]
		public void OverlordSupplyShortageRequestPassesWithoutAMission()
		{
			// The supply request and ordinary roll use the same veto. The Overlord
			// has Cargo, +200 Power, storage and a building-name prerequisite.
			var overlord = TransportNeedCA.EmptyHull(true, true, false, true, true, true, true);
			Assert.That(TransportNeedCA.MissionOnly(true, overlord), Is.False);
			Assert.That(TransportNeedCA.EmptyHull(true, true, false, true, givesPower: true), Is.False);
			Assert.That(TransportNeedCA.EmptyHull(true, true, false, true, stores: true), Is.False);
			Assert.That(TransportNeedCA.EmptyHull(true, true, false, true, prerequisite: true), Is.False);
			Assert.That(TransportNeedCA.MissionOnly(true, TransportNeedCA.EmptyHull(true, true, false, true)), Is.True);
		}

		[Test]
		public void OneBodyPerRequestAndNoSecondQueueBeforeTheOrderAppears()
		{
			Assert.That(TransportNeedCA.NeedsOne(false, false, false, -1, 21), Is.False);
			Assert.That(TransportNeedCA.NeedsOne(true, true, false, -1, 21), Is.False);
			Assert.That(TransportNeedCA.NeedsOne(true, false, true, -1, 21), Is.False);
			Assert.That(TransportNeedCA.NeedsOne(true, false, false, -1, 21), Is.True);
			Assert.That(TransportNeedCA.NeedsOne(true, false, false, 21, 21), Is.False);
			Assert.That(TransportNeedCA.NeedsOne(true, false, true, 21, 22), Is.False);
			Assert.That(TransportNeedCA.NeedsOne(true, false, false, 21, 22), Is.True);
		}
	}
}
