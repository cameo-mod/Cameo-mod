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
	/// <summary>RR_TICK_CENSUS_01 hits #16 and #17: the combat-analysis decay and the tactical-map recheck subtract the elapsed visit ticks (source pins).</summary>
	[TestFixture]
	public sealed class ModuleTimerSourceTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheCombatAnalysisDecaySubtractsTheElapsedVisitTicks()
		{
			var text = Source("mods/Cameo/Traits/BotModules/CombatAnalysisBotModule.cs");
			Assert.That(text, Does.Contain("decayTicks -= ablateDecayInterval.Off(bot.Player, AblationIds.RrDecayInterval) ? 1 : Math.Max(1, OpenRA.Mods.CA.BotVisitClock.Of(bot).Elapsed);"));
			Assert.That(text, Does.Not.Contain("--decayTicks"), "no per-visit decrement remains");
			Assert.That(AblationIds.RrDecayInterval, Is.EqualTo("rr_decay_interval"));
		}

		[Test]
		public void TheTopologyRecheckSubtractsTheElapsedVisitTicks()
		{
			var text = Source("mods/Cameo/Traits/BotModules/TacticalMapBotModule.cs");
			Assert.That(text, Does.Contain("recheckTick -= ablateTopologyRecheck.Off(player, OpenRA.Mods.CA.Traits.AblationIds.RrTopologyRecheck) ? 1 : Math.Max(1, BotVisitClock.Of(bot).Elapsed);"));
			Assert.That(text, Does.Not.Contain("--recheckTick"), "no per-visit decrement remains");
			Assert.That(AblationIds.RrTopologyRecheck, Is.EqualTo("rr_topology_recheck"));
		}
	}
}
