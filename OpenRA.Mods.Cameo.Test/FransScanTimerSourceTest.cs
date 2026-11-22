#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RR_TICK_CENSUS_01 hits #8 to #14: the Fransbot scan timers subtract the elapsed visit ticks (source pins).</summary>
	[TestFixture]
	public sealed class FransScanTimerSourceTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Subtract = "-= OpenRA.Mods.CA.Traits.RrTimerElapsed.Of(bot, ref ablateScanInterval, OpenRA.Mods.CA.Traits.AblationIds.RrFransScan)) > 0)";

		[TestCase("FransStrategicMapBotModule", "scanTicks")]
		[TestCase("FransCombatIntelBotModule", "scanTicks")]
		[TestCase("FransGeneralBotModule", "scanTicks")]
		[TestCase("FransCommandBidBotModule", "scanTicks")]
		[TestCase("FransMineClusterBotModule", "scanTicks")]
		[TestCase("FransEconomicSaturationBotModule", "scanTicks")]
		[TestCase("FransCommanderCoreBotModule", "defaultAttackAnythingScanTicks")]
		public void TheScanTimerSubtractsTheElapsedVisitTicks(string module, string field)
		{
			var text = Source("mods/Fransbot/Traits/" + module + ".cs");
			Assert.That(text, Does.Contain("(" + field + " " + Subtract), module);
			Assert.That(text, Does.Not.Contain("--" + field), module + ": no per-visit decrement remains");
			Assert.That(text, Does.Contain("OpenRA.Mods.CA.Traits.AblationLatch ablateScanInterval;"), module);
		}

		[Test]
		public void TheRowIdIsStable()
		{
			Assert.That(AblationIds.RrFransScan, Is.EqualTo("rr_frans_scan_interval"));
		}
	}
}
