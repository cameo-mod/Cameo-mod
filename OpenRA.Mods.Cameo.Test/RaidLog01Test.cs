using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// RAID-LOG-01: the refusal reason of the raider cap names the same rule as Allows, so the decision row cannot disagree with the gate.
	[TestFixture]
	public sealed class RaidLog01Test
	{
		[Test]
		public void TheRefusalIsNullExactlyWhenAllowsAdmits()
		{
			for (var raiders = 0; raiders <= 12; raiders++)
				for (var total = 0; total <= 40; total++)
					for (var cap = 0; cap <= 100; cap += 5)
						for (var min = 0; min <= 6; min++)
						{
							var allowed = HarassCapCA.Allows(raiders, total, cap, min);
							var refusal = HarassCapCA.Refusal(raiders, total, cap, min);
							Assert.That(refusal == null, Is.EqualTo(allowed),
								$"raiders={raiders} total={total} cap={cap} min={min} refusal={refusal}");
						}
		}

		[Test]
		public void CapReachedIsNamedCapFull()
		{
			// two raiders already at 25% of 8 units: a third would be 300 > 200
			Assert.That(HarassCapCA.Refusal(2, 8, 25, 0), Is.EqualTo(HarassCapCA.RefuseCapFull));
		}

		[Test]
		public void TheMinimumRaidThatCannotFitIsNamedCapMustFitMin()
		{
			// no raider yet, 25% of 8 units = 2 raiders at most, the minimum raid needs 3
			Assert.That(HarassCapCA.Refusal(0, 8, 25, 3), Is.EqualTo(HarassCapCA.RefuseCapMustFitMin));
		}

		[Test]
		public void AdmittedRaidersHaveNoReason()
		{
			Assert.That(HarassCapCA.Refusal(0, 8, 25, 0), Is.Null, "no minimum: one raider fits");
			Assert.That(HarassCapCA.Refusal(0, 20, 25, 3), Is.Null, "25% of 20 units allows 5 raiders, so the minimum raid of 3 fits");
		}

		[Test]
		public void NoCapIsNeverARefusal()
		{
			Assert.That(HarassCapCA.Refusal(40, 40, 100, 6), Is.Null);
		}
	}
}
