#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class ArbiterFeed01Test
	{
		// ARBITER-FEED-01, the pure half (ArbiterFeedCA): R1 cover margin and refusal, the episode clock, R2 the one final wave bar. Inputs are test numbers.

		[Test]
		public void MarginStartsAtTheSizingMarginAndDecaysToTheFloor()
		{
			Assert.That(ArbiterFeedCA.MarginPercentAt(200, 1500, 3000, 0), Is.EqualTo(200));
			Assert.That(ArbiterFeedCA.MarginPercentAt(200, 1500, 3000, 1500), Is.EqualTo(175));
			Assert.That(ArbiterFeedCA.MarginPercentAt(200, 1500, 3000, 3000), Is.EqualTo(150));
			Assert.That(ArbiterFeedCA.MarginPercentAt(200, 1500, 3000, 5000), Is.EqualTo(150), "flat after the decay");
			Assert.That(ArbiterFeedCA.MarginPercentAt(200, 1500, 0, 1), Is.EqualTo(150), "a decay of 0 is the floor at once");
			Assert.That(ArbiterFeedCA.MarginPercentAt(200, 1500, 3000, -10), Is.EqualTo(200), "before the episode: the start");
		}

		[Test]
		public void MarginNeverDropsBelowParityOrAboveTheStart()
		{
			Assert.That(ArbiterFeedCA.MarginPercentAt(200, 500, 3000, 3000), Is.EqualTo(100), "a floor below parity reads as parity (1000 permille)");
			Assert.That(ArbiterFeedCA.MarginPercentAt(120, 4000, 3000, 0), Is.EqualTo(120));
			Assert.That(ArbiterFeedCA.MarginPercentAt(120, 4000, 3000, 3000), Is.EqualTo(120), "a floor above the start is the start");
			Assert.That(ArbiterFeedCA.MarginPercentAt(50, 1000, 3000, 0), Is.EqualTo(100), "a start below parity reads as parity");
			Assert.That(ArbiterFeedCA.MarginPercentAt(900, 1000, 3000, 0), Is.EqualTo(400), "a start above the sizing clamp reads as 400");
		}

		[Test]
		public void RefusalNeedsANeedAndASendableBelowIt()
		{
			Assert.That(ArbiterFeedCA.Refuses(50, 100), Is.True);
			Assert.That(ArbiterFeedCA.Refuses(100, 100), Is.False);
			Assert.That(ArbiterFeedCA.Refuses(0, 0), Is.False, "a need of 0 (the defence there covers the attack) never refuses");
			Assert.That(ArbiterFeedCA.Refuses(-5, 10), Is.True, "a negative sendable reads as 0");
			Assert.That(ArbiterFeedCA.Refuses(5, 0), Is.False);
		}

		[Test]
		public void EpisodeClockContinuesWhileRefusalsKeepComing()
		{
			Assert.That(ArbiterFeedCA.EpisodeStart(100, 200, 250, 100), Is.EqualTo(100), "last refusal 50 ago: the same episode");
			Assert.That(ArbiterFeedCA.EpisodeStart(100, 200, 300, 100), Is.EqualTo(100), "exactly at the close window: still open");
			Assert.That(ArbiterFeedCA.EpisodeStart(100, 200, 400, 100), Is.EqualTo(400), "100 ticks plus one with no refusal: a new episode");
			Assert.That(ArbiterFeedCA.EpisodeStart(-1, -1, 77, 100), Is.EqualTo(77), "no episode yet");
			Assert.That(ArbiterFeedCA.EpisodeStart(100, 200, 202, 0), Is.EqualTo(202), "a close window of 0 reads as 1 tick");
		}

		static ArbiterFeedCA.BarInput Bar(int sinceOrder = 0, bool enemyKnown = false, long enemyValue = 0, int lineMilli = 1500, int baseUnits = 12, int baseValue = 6000) =>
			new(baseUnits, baseValue, 15, 7500, 3, sinceOrder, 1000, 500, enemyKnown, enemyValue, lineMilli);

		[Test]
		public void NoTierLimitReturnsTheAgeBar()
		{
			var r = ArbiterFeedCA.FinalBar(Bar(baseUnits: 0, baseValue: 0, sinceOrder: 9000, enemyKnown: true, enemyValue: 100));
			Assert.That(r, Is.EqualTo(new ArbiterFeedCA.BarResult(15, 7500, ArbiterFeedCA.BarWhy.Age)));
		}

		[Test]
		public void AgeBarStandsWithoutAnExit()
		{
			Assert.That(ArbiterFeedCA.FinalBar(Bar()), Is.EqualTo(new ArbiterFeedCA.BarResult(15, 7500, ArbiterFeedCA.BarWhy.Age)));
			Assert.That(ArbiterFeedCA.FinalBar(Bar(sinceOrder: 1000)), Is.EqualTo(new ArbiterFeedCA.BarResult(15, 7500, ArbiterFeedCA.BarWhy.Age)), "the onset is exclusive");
			Assert.That(ArbiterFeedCA.FinalBar(Bar(enemyKnown: true, enemyValue: 10000)), Is.EqualTo(new ArbiterFeedCA.BarResult(15, 7500, ArbiterFeedCA.BarWhy.Age)), "a big enemy never raises the bar");
			Assert.That(ArbiterFeedCA.FinalBar(Bar(enemyKnown: true, enemyValue: 2000, lineMilli: 0)), Is.EqualTo(new ArbiterFeedCA.BarResult(15, 7500, ArbiterFeedCA.BarWhy.Age)), "no line, no value exit");
		}

		[Test]
		public void TimeExitScalesTheTierBarDownToItsFloor()
		{
			Assert.That(ArbiterFeedCA.FinalBar(Bar(sinceOrder: 1500)), Is.EqualTo(new ArbiterFeedCA.BarResult(9, 4500, ArbiterFeedCA.BarWhy.Time)), "halfway: factor 750");
			Assert.That(ArbiterFeedCA.FinalBar(Bar(sinceOrder: 3000)), Is.EqualTo(new ArbiterFeedCA.BarResult(6, 3000, ArbiterFeedCA.BarWhy.Time)), "at the floor: factor 500");
			Assert.That(ArbiterFeedCA.FinalBar(Bar(sinceOrder: 90000)), Is.EqualTo(new ArbiterFeedCA.BarResult(6, 3000, ArbiterFeedCA.BarWhy.Time)), "flat after the decay");
		}

		[Test]
		public void ValueExitLowersTheBarToTheEngageLineOverTheEnemy()
		{
			Assert.That(ArbiterFeedCA.FinalBar(Bar(enemyKnown: true, enemyValue: 2000)), Is.EqualTo(new ArbiterFeedCA.BarResult(6, 3000, ArbiterFeedCA.BarWhy.Value)));
			Assert.That(ArbiterFeedCA.FinalBar(Bar(sinceOrder: 1500, enemyKnown: true, enemyValue: 2000)),
				Is.EqualTo(new ArbiterFeedCA.BarResult(6, 3000, ArbiterFeedCA.BarWhy.Time | ArbiterFeedCA.BarWhy.Value)), "time first, then value");
		}

		[Test]
		public void JoinFloorHoldsTheBarUp()
		{
			// Enemy 400 x 1.5 = 600 would be 2 units; the join floor keeps 3 units and the matching 1,500 of the tier value.
			Assert.That(ArbiterFeedCA.FinalBar(Bar(enemyKnown: true, enemyValue: 400)), Is.EqualTo(new ArbiterFeedCA.BarResult(3, 1500, ArbiterFeedCA.BarWhy.Value)));
		}
	}
}
