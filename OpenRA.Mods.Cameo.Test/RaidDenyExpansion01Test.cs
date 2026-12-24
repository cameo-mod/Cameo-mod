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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class RaidDenyExpansion01Test
	{
		[TestCase(true, 0, 2999, 3000, true)]
		[TestCase(true, 0, 3000, 3000, false)]
		[TestCase(true, -1, 25, 3000, false)]
		[TestCase(true, 26, 25, 3000, false)]
		[TestCase(false, 25, 25, 3000, false)]
		[TestCase(true, 25, 25, 0, false)]
		public void FirstSightingWindow(bool remote, int first, int now, int window, bool expected)
		{
			Assert.That(RaidDenyExpansion.Recent(remote, first, now, window), Is.EqualTo(expected));
		}

		[TestCase(true, false, true)]
		[TestCase(false, true, true)]
		[TestCase(false, false, false)]
		public void FarDiscoveryCannotPullAHuntingGroupAway(bool forming, bool returning, bool switchSite)
		{
			var window = RaidDenyExpansion.Window(forming, returning, 3000);
			var recent = RaidDenyExpansion.Recent(true, 4900, 5000, window);
			Assert.That(RaidDenyExpansion.Prefer(recent, true, 900, 8, false, true, 0, 3), Is.EqualTo(switchSite));
		}

		[Test]
		public void LastSightDoesNotRefreshAge()
		{
			var seen = new BotObservedEnemy(5, default, 3500, true, false, null, 1400, 100);
			var site = new PressureSite(seen.ActorId, seen.Location, seen.LastSeenTick, PressureSiteKind.EnemyHarvester)
			{
				FirstSeenTick = seen.FirstSeenTick
			};

			Assert.That(RaidDenyExpansion.Recent(true, site.FirstSeenTick, 3500, 3000), Is.False);
			Assert.That(new BotObservedEnemy(6, default, 3500, false, true, null).FirstSeenTick, Is.EqualTo(-1));
			Assert.That(new PressureSite(6, default, 3500, PressureSiteKind.EnemyRefinery).FirstSeenTick, Is.EqualTo(-1));
		}

		[Test]
		public void FreshRemoteBeatsOldRemoteThenUseOriginalOrdering()
		{
			Assert.That(RaidDenyExpansion.Prefer(true, true, 900, 8, false, true, 9, 3), Is.True);
			Assert.That(RaidDenyExpansion.Prefer(false, true, 9, 3, true, true, 900, 8), Is.False);
			Assert.That(RaidDenyExpansion.Prefer(false, true, 900, 8, false, false, 9, 3), Is.True);
			Assert.That(RaidDenyExpansion.Prefer(false, false, 9, 3, false, true, 900, 8), Is.False);
			Assert.That(RaidDenyExpansion.Prefer(true, true, 9, 8, true, true, 16, 3), Is.True);
			Assert.That(RaidDenyExpansion.Prefer(true, true, 9, 3, true, true, 9, 8), Is.True);
			Assert.That(RaidDenyExpansion.Prefer(false, true, 9, 8, false, true, 9, 3), Is.False);
		}
	}
}
