#region Copyright & License Information
/*
 * Cameo mod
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
