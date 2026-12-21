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
	/// <summary>A50: the retail salvage crate outcome order (EA SalvageCrateCollide.cpp 75 to 115).</summary>
	[TestFixture]
	public sealed class SalvageCrateTest
	{
		[Test]
		public void ArmorComesFirstWheneverTheCollectorCanTakeIt()
		{
			Assert.That(SalvageCrateAction.Decide(true, true, true, 0, 25), Is.EqualTo(SalvageOutcome.Armor));
		}

		[Test]
		public void WeaponComesBeforeLevelAndMoney()
		{
			Assert.That(SalvageCrateAction.Decide(false, true, true, 0, 25), Is.EqualTo(SalvageOutcome.Weapon));
		}

		[TestCase(0, SalvageOutcome.Level)]
		[TestCase(24, SalvageOutcome.Level)]
		[TestCase(25, SalvageOutcome.Money)]
		[TestCase(99, SalvageOutcome.Money)]
		public void LevelHasTwentyFivePercentThenMoney(int roll, SalvageOutcome expected)
		{
			Assert.That(SalvageCrateAction.Decide(false, false, true, roll, 25), Is.EqualTo(expected));
		}

		[Test]
		public void AFullyUpgradedUnitThatCannotLevelTakesMoney()
		{
			Assert.That(SalvageCrateAction.Decide(false, false, false, 0, 25), Is.EqualTo(SalvageOutcome.Money));
		}
	}
}
