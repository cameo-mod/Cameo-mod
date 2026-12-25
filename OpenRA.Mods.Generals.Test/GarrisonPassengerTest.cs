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

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public sealed class GarrisonPassengerTest
	{
		[Test]
		public void BuildingWithAGarrisonPhraseGetsIt()
		{
			Assert.That(GarrisonPassenger.ChoosePhrase("Action", true, true, "Garrison"), Is.EqualTo("Garrison"));
		}

		[Test]
		public void TransportKeepsThePassengerPhrase()
		{
			Assert.That(GarrisonPassenger.ChoosePhrase("Action", false, true, "Garrison"), Is.EqualTo("Action"));
		}

		[Test]
		public void BuildingWithoutAGarrisonPhraseInTheVoiceSetKeepsThePassengerPhrase()
		{
			Assert.That(GarrisonPassenger.ChoosePhrase("Move", true, false, "Garrison"), Is.EqualTo("Move"));
		}

		[TestCase(true, true)]
		[TestCase(true, false)]
		[TestCase(false, true)]
		[TestCase(false, false)]
		public void NoEnterableOrderMeansNoVoice(bool building, bool has)
		{
			Assert.That(GarrisonPassenger.ChoosePhrase(null, building, has, "Garrison"), Is.Null);
		}
	}
}
