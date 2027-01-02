#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>The Tunnel Network's rules: room 10 over all tunnels, own units, heal in 5 s, last tunnel, sell, capture.</summary>
	[TestFixture]
	public sealed class GeneralsTunnelTest
	{
		const int Room = 10;

		[Test]
		public void RoomIsSharedOverEveryTunnelAndFullShowsBlocked()
		{
			// Six went in at one tunnel and four at another: the network counts ten, whichever door is clicked.
			Assert.That(GeneralsTunnelRules.MayEnter(true, true, 6 + 3, 0, 1, Room), Is.True);
			Assert.That(GeneralsTunnelRules.MayEnter(true, true, 6 + 4, 0, 1, Room), Is.False);
			Assert.That(GeneralsTunnelRules.MayEnter(true, true, 6, 4, 1, Room), Is.False, "units on their way count");
		}

		[Test]
		public void OnlyTheOwnersUnitsOfAKindTheTunnelTakes()
		{
			Assert.That(GeneralsTunnelRules.MayEnter(false, true, 0, 0, 1, Room), Is.False, "an ally or an enemy");
			Assert.That(GeneralsTunnelRules.MayEnter(true, false, 0, 0, 1, Room), Is.False, "another faction's unit or an aircraft");
		}

		[Test]
		public void TheLastTunnelLostOrCapturedCavesIn()
		{
			Assert.That(GeneralsTunnelRules.CaveIn(0), Is.True);
			Assert.That(GeneralsTunnelRules.CaveIn(1), Is.False, "another tunnel stands: the units stay inside the old owner's network");
		}

		[Test]
		public void TheDoorTheTunnelOpensAgainIsWhereTheEngineKeepsIt()
		{
			// GeneralsTunnel sets the engine's private door state back to its first value. This fails if an engine update moves it.
			Assert.That(GeneralsTunnel.Door, Is.Not.Null);
			Assert.That(Enum.GetName(GeneralsTunnel.Door.FieldType, 0), Is.EqualTo("Free"));
		}

		[Test]
		public void SellingTheLastTunnelLetsThemOut()
		{
			Assert.That(GeneralsTunnelRules.EjectOnSell(0), Is.True);
			Assert.That(GeneralsTunnelRules.EjectOnSell(2), Is.False);
		}
	}
}
