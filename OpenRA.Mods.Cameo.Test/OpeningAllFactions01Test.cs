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
	// OPENING-ALL-FACTIONS-01 (USER 11-22; row opening_all_factions_01): the pure ban rule.
	[TestFixture]
	public sealed class OpeningAllFactions01Test
	{
		[Test]
		public void TheThirdBarracksWaitsForTheFirstRefinery()
		{
			var ban = new OpeningBanCA();
			ban.Started(true, false, false);
			ban.Started(false, true, false);
			Assert.That(ban.HoldsBarracks(true), Is.False, "the 2nd barracks may start");
			ban.Started(false, true, false);
			Assert.That(ban.HoldsBarracks(true), Is.True, "never a 3rd before the refinery");
			Assert.That(ban.HoldsBarracks(false), Is.False);
			ban.Started(false, false, true);
			Assert.That(ban.HoldsBarracks(true), Is.False, "the ban ends with the first refinery start");
		}

		[Test]
		public void TheRefineryIsNoLaterThanTheFourthNonPowerStart()
		{
			var ban = new OpeningBanCA();
			for (var i = 0; i < 5; i++)
				ban.Started(true, false, false);

			ban.Started(false, true, false);
			ban.Started(false, false, false);
			Assert.That(ban.AtRefineryTurn, Is.False, "power plants never count");
			ban.Started(false, false, false);
			Assert.That(ban.HoldsForRefinery(100, true, false), Is.True);
		}

		[Test]
		public void ADefenceUnderThreatPassesTheRefineryTurn()
		{
			var ban = new OpeningBanCA();
			ban.Started(false, true, false);
			ban.Started(false, true, false);
			ban.Started(false, false, false);
			Assert.That(ban.HoldsForRefinery(100, true, true), Is.False, "a defence may be built while the base is threatened");
			Assert.That(ban.HoldsForRefinery(100, true, false), Is.True, "without a threat it waits like everything else");
			Assert.That(ban.HoldsBarracks(true), Is.True, "the barracks ban has no exception");
		}

		[Test]
		public void ARefineryThatCannotStartIsAwaitedForSevenHundredFiftyTicks()
		{
			var ban = new OpeningBanCA();
			for (var i = 0; i < 3; i++)
				ban.Started(false, false, false);

			Assert.That(ban.HoldsForRefinery(100, true, false), Is.True);
			Assert.That(ban.HoldsForRefinery(850, true, false), Is.True);
			Assert.That(ban.HoldsForRefinery(851, true, false), Is.False);
		}

		[Test]
		public void TheWaitForTheRefineryCannotStopTheBase()
		{
			var ban = new OpeningBanCA();
			for (var i = 0; i < 3; i++)
				ban.Started(false, false, false);

			Assert.That(ban.HoldsForRefinery(100, false, false), Is.False, "no refinery to start, nothing to wait for");
			Assert.That(ban.HoldsForRefinery(200, true, false), Is.True);
			Assert.That(ban.HoldsForRefinery(200 + OpeningBanCA.RefineryWaitBoundTicks, true, false), Is.True);
			Assert.That(ban.HoldsForRefinery(201 + OpeningBanCA.RefineryWaitBoundTicks, true, false), Is.False);
			Assert.That(ban.HoldsForRefinery(202 + OpeningBanCA.RefineryWaitBoundTicks, true, false), Is.False, "released for good");
			Assert.That(AblationIds.OpeningAllFactions01, Is.EqualTo("opening_all_factions_01"));
		}
	}
}
