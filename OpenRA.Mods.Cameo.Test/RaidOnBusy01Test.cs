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
	public class RaidOnBusy01Test
	{
		[TestCase(true, 300, 30, true)]
		[TestCase(false, 0, 40, false)]
		[TestCase(true, -1, 40, false)]
		[TestCase(true, 301, 40, false)]
		[TestCase(true, 0, 29, false)]
		public void RequiresContactAgeAndSeparation(bool contact, int age, int cells, bool expected)
		{
			var fact = new BotArmyBusyFact(default, 6000, 800, 100, 400, age, contact);
			Assert.That(RaidBusyWindow.Allows(fact, new CPos(cells, 0), 300, 30), Is.EqualTo(expected));
		}

		[Test]
		public void FormationCannotTransferTheOpportunityToAnotherSeatOrToACloseSite()
		{
			var site = new CPos(18, 24);
			Assert.That(RaidBusyWindow.Matches(7u, 7u, default, site, 30), Is.True);
			Assert.That(RaidBusyWindow.Matches(7u, 8u, default, site, 30), Is.False);
			Assert.That(RaidBusyWindow.Matches(7u, null, default, site, 30), Is.False);
			Assert.That(RaidBusyWindow.Matches(7u, 7u, default, site, 31), Is.False);
		}

		[Test]
		public void FailurePreservesBackoffEvenDuringContact()
		{
			Assert.That(RaidBusyWindow.CanAdvance(true, true, false, false, true), Is.False);
			Assert.That(RaidBusyWindow.CanAdvance(true, false, true, true, true), Is.False);
			Assert.That(RaidBusyWindow.CanAdvance(true, false, false, true, false), Is.False);
			Assert.That(RaidBusyWindow.CanAdvance(true, false, false, true, true), Is.True);
			Assert.That(RaidBusyWindow.CanAdvance(false, false, false, false, false), Is.False);
		}

		[Test]
		public void OnlyInsideAnArmedRepeatWindowAfterThePickInterval()
		{
			Assert.That(RaidBusyWindow.ProbeDue(99, 1500, 100, true), Is.False);
			Assert.That(RaidBusyWindow.ProbeDue(100, 1500, 100, true), Is.True);
			Assert.That(RaidBusyWindow.ProbeDue(100, 1500, 100, false), Is.False);
			Assert.That(RaidBusyWindow.ProbeDue(100, 1500, 1500, true), Is.False);
			Assert.That(RaidBusyWindow.ProbeDue(1500, 1500, 100, true), Is.False);
		}
	}
}
