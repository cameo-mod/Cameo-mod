#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public sealed class SupplyDropTest
	{
		[Test]
		public void SixCratesAddUpToTheDelivery()
		{
			var total = 0;
			for (var i = 0; i < 6; i++)
				total += GeneralsSupplyDropRules.Share(3600, 6, i);

			Assert.That(total, Is.EqualTo(3600));
			Assert.That(GeneralsSupplyDropRules.Share(100, 6, 0), Is.EqualTo(17));
			Assert.That(GeneralsSupplyDropRules.Share(100, 6, 5), Is.EqualTo(16));
		}

		[Test]
		public void ThePlaneComesFromTheNearestEdge()
		{
			Assert.That(GeneralsSupplyDropRules.NearestEdge(new[] { 900, 300, 500, 800 }), Is.EqualTo(1));
			Assert.That(GeneralsSupplyDropRules.NearestEdge(new[] { 200, 300, 200, 800 }), Is.EqualTo(0));
		}

		[Test]
		public void ACrateDriftsFromThePlaneOntoItsSpot()
		{
			Assert.That(GeneralsSupplyDropRules.Lerp(1000, 0, 0, 2560), Is.EqualTo(1000));
			Assert.That(GeneralsSupplyDropRules.Lerp(1000, 0, 1280, 2560), Is.EqualTo(500));
			Assert.That(GeneralsSupplyDropRules.Lerp(1000, 0, 2600, 2560), Is.EqualTo(0));
		}
	}
}
