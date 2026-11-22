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
	/// <summary>RR_TICK_CENSUS_01 hits #6 and #7: the harvester cooldowns subtract the elapsed visit ticks (source pins).</summary>
	[TestFixture]
	public sealed class HarvesterCooldownSourceTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Harvester = "mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs";

		[Test]
		public void TheRespondToAttackCooldownSubtractsTheElapsedVisitTicks()
		{
			var text = Source(Harvester);
			Assert.That(text, Does.Contain("respondToAttackCooldown -= ablateRespondCooldown.Off(player, AblationIds.RrRespondCooldown) ? 1 : Math.Max(1, BotVisitClock.Of(bot).Elapsed);"));
			Assert.That(text, Does.Not.Contain("respondToAttackCooldown--"), "no per-visit decrement remains");
			Assert.That(AblationIds.RrRespondCooldown, Is.EqualTo("rr_respond_cooldown"));
		}

		[Test]
		public void TheNoResourcesCooldownStaysAScanCounter()
		{
			// Census #7 is NOT a tick countdown: HarvestIfAble pops a harvester once per idle-harvester scan, and that scan is
			// already a BotCooldown in world ticks (ScanForIdleHarvestersInterval), so the 5 "scans" are 5 scan intervals at any N.
			var text = Source(Harvester);
			Assert.That(text, Does.Contain("h.NoResourcesCooldown--;"));
			Assert.That(text, Does.Contain("HarvesterScanCooldown.Reload(ref scanForIdleHarvestersCooldown, tick, Info.ScanForIdleHarvestersInterval);"));
		}

		[TestCase(1, 40)]
		[TestCase(1, 30)]
		[TestCase(8, 30)]
		public void ElapsedOneMatchesTheOldDecrementAndEightGivesTheNominalWindow(int elapsed, int start)
		{
			// old: --cooldown per visit; new: -= elapsed per visit. At elapsed 1 the two are identical, at N = 8 the cooldown
			// expires after start world ticks rounded up to the visit grid, not after start * 8.
			var cooldown = start;
			var worldTicks = 0;
			while (cooldown > 0)
			{
				worldTicks += elapsed;
				cooldown -= Math.Max(1, elapsed);
			}

			Assert.That(worldTicks, Is.EqualTo((start + elapsed - 1) / elapsed * elapsed));
		}
	}
}
