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
	// B6 F2 (Fable 6ac4d2dc; Orchestrator 12-12): the behavioural pins through the pure seams, no runtime harness. The production call sites call the
	// same functions, so these tests fail if the armed decision changes. Off = today: every switch-off case below returns the master answer.
	[TestFixture]
	public sealed class B6UnitAdmissionSeams01Test
	{
		[Test]
		public void TwoCategoriesStartAtZeroCashAndAcrossANegativeVirtualBank()
		{
			// gate 18: the all-categories sweep does not stop on cash while armed, at zero and below zero.
			Assert.That(ProdBusyCA.SweepStops(true, true, false, 0, 5000, 0, 1000), Is.False, "zero bank: the sweep goes on to the second category");
			Assert.That(ProdBusyCA.SweepStops(true, true, false, -500, 5000, -500, 1000), Is.False, "negative virtual bank: the same");
			Assert.That(ProdBusyCA.SweepStops(false, true, false, 0, 5000, 0, 1000), Is.True, "off: the old reserve-floor stop");

			// gate 9: each start passes the affordability half with no test on the pass bank while armed.
			Assert.That(CashLedger.UnitPassAffords(true, 0, 300), Is.True, "zero bank");
			Assert.That(CashLedger.UnitPassAffords(true, -300, 300), Is.True, "negative virtual bank");
			Assert.That(CashLedger.UnitPassAffords(false, 0, 300), Is.False, "off: today's afford test refuses at zero");
			Assert.That(CashLedger.UnitPassAffords(false, 300, 300), Is.True, "off: a bank that covers the price admits");
			Assert.That(CashLedger.UnitPassAffords(false, 299, 300), Is.False, "off: one short refuses");

			// two starts in one pass: the first takes the bank to -200 (virtual), the second still admits while armed.
			var bank = 300;
			Assert.That(CashLedger.UnitPassAffords(true, bank, 500), Is.True, "first start");
			bank -= 500;
			Assert.That(bank, Is.EqualTo(-200));
			Assert.That(CashLedger.UnitPassAffords(true, bank, 400), Is.True, "second start after the bank crossed below zero");
			Assert.That(CashLedger.UnitPassAffords(false, bank, 400), Is.False, "off: the second start refuses");
		}

		[Test]
		public void S9WaivesTheAfterCapTestOnlyWhileArmedAndNeedParityHoldsAtTheLine()
		{
			// The unit-cap spend trigger: CapSpareLine at the neutral permille is the prior (1000).
			var line = CashLiveness.CapSpareLine(1000, 1000);
			Assert.That(line, Is.EqualTo(1000));

			// Need decision (shared by both switch states): below the line the waiver does not open, so the need hold refuses in both modes.
			Assert.That(CashLiveness.CapSpare(true, line - 1, line), Is.False, "below the line: the need hold refuses in both modes");

			// At and above the line the waiver opens; from there the S9 start depends on the switch only.
			Assert.That(CashLiveness.CapSpare(true, line, line), Is.True, "at the line: waived");
			Assert.That(CashLiveness.CapSpare(true, line + 500, line), Is.True, "above the line: waived");

			// Gate 19 with a snapshot bank under the price: off refuses at A6, armed starts the S9.
			Assert.That(CashLedger.AdmitStage(false, BaseBuildStage.S9ExtraDefence, 900, 1000, 0), Is.False, "off: A6 refuses");
			Assert.That(CashLedger.AdmitStage(true, BaseBuildStage.S9ExtraDefence, 900, 1000, 0), Is.True, "armed: S9 has no A6 test");

			// With the OUTMATCH extra reserve (1500) on the S9 line: off refuses (2000 - 1000 < 1500), armed starts (no reserve test on the armed S9 path).
			Assert.That(CashLedger.AdmitStage(false, BaseBuildStage.S9ExtraDefence, 2000, 1000, 1500), Is.False, "off: the reserve holds the S9 start");
			Assert.That(CashLedger.AdmitStage(true, BaseBuildStage.S9ExtraDefence, 2000, 1000, 1500), Is.True, "armed: the S9 start skips the reserve too");

			// Gate 19 keeps A6 for the other stages while armed (S10 is B5's).
			Assert.That(CashLedger.AdmitStage(true, BaseBuildStage.S10Fractions, 900, 1000, 0), Is.False, "armed: S10 keeps its A6 test");
		}
	}
}
