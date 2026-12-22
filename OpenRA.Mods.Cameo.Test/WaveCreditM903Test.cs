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
	public class WaveCreditM903Test
	{
		[TestCase(6, 10, 4, 3, 6, true)]
		[TestCase(6, 10, 6, 3, 6, false)]
		[TestCase(6, 6, 4, 3, 6, false)]
		[TestCase(6, 10, 4, 6, 6, false)]
		[TestCase(6, 10, 4, 3, 7, false)]
		public void OnlyBindingFloor(int floor, int tier, int natural, int join, int arrived, bool expected) =>
			Assert.That(SquadManagerBotModuleCA.FloorDecides(floor, tier, natural, join, arrived), Is.EqualTo(expected));

		[Test]
		public void HiddenKillCannotChangeObservedSurvival()
		{
			const int sent = 1000, visible = 400, omitted = 700;
			// Only the fixture knows the omitted amount. The wave was wiped even in a profitable exchange.
			Assert.That(visible + omitted, Is.GreaterThan(sent));
			Assert.That(SquadManagerBotModuleCA.WaveSurvivalSign(true, 6, 0, sent, visible), Is.EqualTo(1));
			Assert.That(SquadManagerBotModuleCA.WaveSurvivalSign(true, 6, 0, sent, visible + omitted), Is.Zero);
		}

		[TestCase(true, 10, 0, 999, 1)]
		[TestCase(true, 10, 0, 1000, 0)]
		[TestCase(true, 10, 0, 1500, 0)]
		[TestCase(true, 10, 7, 0, 0)]
		[TestCase(true, 10, 8, 0, -1)]
		[TestCase(true, 6, 5, 0, -1)]
		[TestCase(false, 10, 10, 0, 0)]
		[TestCase(false, 10, 0, 0, 0)]
		[TestCase(true, 13, 0, 0, 0)]
		public void OnlyDecisiveContact(bool contact, int count, int alive, int visibleCredit, int sign) =>
			Assert.That(SquadManagerBotModuleCA.WaveSurvivalSign(contact, count, alive, 1000, visibleCredit), Is.EqualTo(sign));
	}
}
#endif
