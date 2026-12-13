#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CAPSPARE-LEARN-01: the CapSpareCash learnable (registry row cash.cap_spare_cash). The learned permille scales the prior through the pure
	// function CashLiveness.CapSpareLine (half-up rounding as RefineryLearn.Resolve, factor clamped to the row bounds 0..5000). Not gated by the
	// B6 switch: the knob is its own learnable and is read only while cl_cap_spend is armed (Fable F3 ruling).
	[TestFixture]
	public sealed class CapSpareLearnTest
	{
		const string Base = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheLearnedPermilleScalesThePriorNonNeutrally()
		{
			Assert.That(CashLiveness.CapSpareLine(1000, 1000), Is.EqualTo(1000), "1000 permille = the prior");
			Assert.That(CashLiveness.CapSpareLine(1000, 500), Is.EqualTo(500), "500 permille halves the prior");
			Assert.That(CashLiveness.CapSpareLine(1000, 2000), Is.EqualTo(2000), "2000 permille doubles the prior");
			Assert.That(CashLiveness.CapSpareLine(1000, 0), Is.EqualTo(0), "0 permille = no spend trigger");
		}

		[Test]
		public void TheScaleRoundsHalfUpLikeRefineryLearn()
		{
			Assert.That(CashLiveness.CapSpareLine(3, 500), Is.EqualTo(2), "1.5 rounds up, as RefineryLearn.Resolve does (truncation would give 1)");
			Assert.That(CashLiveness.CapSpareLine(1, 400), Is.EqualTo(0), "0.4 rounds down");
		}

		[Test]
		public void TheFactorIsClampedToTheRowBoundsAndTheResultStaysInRange()
		{
			Assert.That(CashLiveness.CapSpareMaxPermille, Is.EqualTo(5000), "the row max");
			Assert.That(CashLiveness.CapSpareLine(1000, -5), Is.EqualTo(0), "floor 0");
			Assert.That(CashLiveness.CapSpareLine(1000, 99999), Is.EqualTo(5000), "factor clamped to the row max");
			Assert.That(CashLiveness.CapSpareLine(int.MaxValue, 5000), Is.EqualTo(int.MaxValue), "no overflow");
		}

		[Test]
		public void TheBaseBuilderReadsTheKnobThroughThePureFunctionOnly()
		{
			var bb = Source(Base);
			Assert.That(bb, Does.Contain("public const string CapSpareKnob = \"cash.cap_spare_cash\";"), "the registry knob name");
			Assert.That(bb, Does.Contain("return CashLiveness.CapSpareLine(Info.CapSpareCash, permille);"), "the learned value goes through the pure function");
			Assert.That(bb, Does.Contain("? learned : 1000;"), "no prior-side clamp: the pure function owns the bounds");
			Assert.That(bb, Does.Not.Contain("(long)Info.CapSpareCash * permille / 1000"), "the old truncating scale is gone");
		}
	}
}
