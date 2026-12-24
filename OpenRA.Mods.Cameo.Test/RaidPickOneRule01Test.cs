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
	public class RaidPickOneRule01Test
	{
		static PressureSite Site(uint id, int x, uint owner, int first) =>
			new PressureSite(id, new CPos(x, 0), 1000, PressureSiteKind.EnemyRefinery)
			{ ObservedOwner = owner, FirstSeenTick = first };

		static RaidPickCA? Shared(uint? owner, int window, uint? deferred, uint? previous, params PressureSite[] sites)
		{
			RaidPickCA? best = null;
			foreach (var site in sites)
			{
				if (!RaidPickCA.Admit(site, 50, 50, true, false, owner, default, 30))
					continue;
				var pick = RaidPickCA.Score(site, 50, deferred, previous, site.Location.X >= 10, default, 1000, window);
				if (!best.HasValue || pick.Beats(best.Value))
					best = pick;
			}

			return best;
		}

		[Test]
		public void DeferredMustStillQualify()
		{
			var near = Site(1, 29, 7, 999);
			var other = Site(2, 31, 8, 999);
			var far = Site(3, 60, 7, 0);
			Assert.That(Shared(7, 100, 1, null, near, other, far)?.Site, Is.EqualTo(far));
			Assert.That(Shared(7, 100, 1, null, near, other), Is.Null);
			Assert.That(RaidPickCA.Admit(near, 50, 50, true, true, 7, default, 30), Is.True);
			Assert.That(RaidPickCA.Admit(far, 51, 50, true, false, 7, default, 30), Is.False);
		}

		[Test]
		public void RemoteDiscoveryAndLegacyOrder()
		{
			var local = Site(1, 2, 7, 998);
			var old = Site(2, 15, 8, 0);
			var fresh = Site(3, 60, 7, 999);
			var pick = Shared(null, 100, null, null, local, old, fresh);
			Assert.That(pick?.Site, Is.EqualTo(fresh));
			Assert.That(pick?.Remote, Is.True);
			Assert.That(pick?.Recent, Is.True);
			Assert.That(Shared(null, 100, null, 3, old, fresh)?.Site, Is.EqualTo(old));
			Assert.That(Shared(null, 0, null, null, local, fresh, old)?.Site, Is.EqualTo(old));
			Assert.That(Shared(null, 0, null, 2, old, local)?.Site, Is.EqualTo(local));
			Assert.That(Shared(null, 0, 2, 2, fresh, old)?.Site, Is.EqualTo(old));
			Assert.That(Shared(null, 0, null, null, old with { ActorId = 4 }, old)?.Site, Is.EqualTo(old));
		}
	}
}
