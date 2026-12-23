#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PowerSettlementM903Test
	{
		static List<LearnSignal> Settle(int supply, int demand, int factor, int margin, int finalDemand,
			uint birth = 17, uint episode = 2, int elapsed = 750, bool loss = false)
		{
			var tracker = new PowerSettlement();
			for (var i = 1; i <= 4; i++)
			{
				var tick = i * 1000;
				tracker.Begin(tick, 750, 30, "plant", new PowerSettlement.Facts(supply, demand, 100, factor, margin, 7), true);
				tracker.Receipt(tick + 5, "plant", 7, 2, BotQueueTransitionKind.Queued, true, 0);
				tracker.Receipt(tick + 350, "plant", 7, episode, BotQueueTransitionKind.Placed, true, birth);
				tracker.Sample(tick + 400, supply + 100, demand, false);
				tracker.Sample(tick + elapsed, supply + (loss ? 0 : 100), finalDemand, false);
				tracker.Sample(tick + elapsed + 1, supply + 100, finalDemand, false);
			}

			var rows = new List<LearnSignal>();
			tracker.Collect(new LearnGameEnd(5000, 1), rows, null);
			return rows;
		}

		[Test]
		public void BothMinimumsAndEqualityProtectAgainstDownVotes()
		{
			foreach (var pair in new[]
			{
				Settle(690, 500, 1200, 200, 500), Settle(2399, 2000, 1200, 200, 2000),
				Settle(700, 500, 1200, 300, 500), Settle(2400, 2000, 1400, 200, 2000),
				Settle(1199, 1000, 1200, 200, 1000)
			})
			{
				Assert.That(pair.Count, Is.EqualTo(2));
				Assert.That(pair.All(r => r.Value == null), Is.True);
			}
		}

		[TestCase(740, 500, 1200, 300, 500, "power.target_margin", -1)]
		[TestCase(2550, 2000, 1400, 200, 2000, "power.target_factor", -1)]
		[TestCase(690, 500, 1200, 200, 791, "power.target_margin", 1)]
		[TestCase(2399, 2000, 1200, 200, 2500, "power.target_factor", 1)]
		public void OnlyBindingBranchVotes(int supply, int demand, int factor, int margin, int finalDemand, string key, int sign)
		{
			var rows = Settle(supply, demand, factor, margin, finalDemand);
			var voted = rows.Single(r => r.Value.HasValue);
			Assert.That(voted.Knob, Is.EqualTo(key));
			Assert.That(voted.Value, Is.EqualTo((double)sign));
			Assert.That(voted.Events, Is.EqualTo(sign > 0 ? (4, 0) : (0, 4)));
			Assert.That(rows.Single(r => r.Knob != key).Events, Is.EqualTo((0, 0)));
		}

		[Test]
		public void IncompleteAmbiguousOrLateNeverVotes()
		{
			foreach (var pair in new[]
			{
				Settle(740, 500, 1200, 300, 500, birth: 0), Settle(740, 500, 1200, 300, 500, episode: 3),
				Settle(740, 500, 1200, 300, 500, elapsed: 781), Settle(740, 500, 1200, 300, 500, loss: true),
				Settle(740, 500, 1200, 300, 740), Settle(740, 500, 1200, 300, 499)
			})
				Assert.That(pair.All(r => r.Value == null), Is.True);
		}
	}
}
#endif
